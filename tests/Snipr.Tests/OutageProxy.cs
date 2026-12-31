using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Snipr.Tests;

/// <summary>Sits between a service and something it depends on, so that a test can take away its own connection and nobody else's.</summary>
public sealed partial class OutageProxy : IAsyncDisposable
{
    private readonly Uri _target;
    private IPEndPoint _address = new(IPAddress.Loopback, 0);
    private TcpListener _listener = null!;
    private CancellationTokenSource _stopping = new();
    private volatile TaskCompletionSource _flowing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="connectionString">The first address in it is the one that is replaced.</param>
    public OutageProxy(string connectionString)
    {
        _target = new Uri(Address().Match(connectionString).Value);
        _flowing.SetResult();
        Start();
        ConnectionString = Address().Replace(connectionString, $"{_target.Scheme}://{_address}", count: 1);
    }

    public string ConnectionString { get; }

    /// <summary>Connections stay open and new ones are accepted, but nothing is answered: the hardest kind of outage to notice.</summary>
    public void Freeze() => _flowing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Resume() => _flowing.TrySetResult();

    /// <summary>Connections break, and new ones are refused.</summary>
    public void Stop()
    {
        _stopping.Cancel();
        _listener.Stop();
    }

    /// <summary>Accepts connections again after <see cref="Stop"/>, at the same address.</summary>
    public void Start()
    {
        _stopping = new CancellationTokenSource();
        _listener = new TcpListener(_address);
        _listener.Start();
        // A stopped listener forgets which port it was given.
        _address = (IPEndPoint)_listener.LocalEndpoint;
        _ = AcceptAsync(_listener, _stopping.Token);
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    [GeneratedRegex(@"\w+://[^/;]+")]
    private static partial Regex Address();

    private async Task AcceptAsync(TcpListener listener, CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                _ = RelayAsync(await listener.AcceptTcpClientAsync(stopping), stopping);
            }
        }
        catch (Exception) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task RelayAsync(TcpClient client, CancellationToken stopping)
    {
        using var service = client;
        using var target = new TcpClient();
        try
        {
            await target.ConnectAsync(_target.Host, _target.Port, stopping);
            await Task.WhenAny(
                CopyAsync(service.GetStream(), target.GetStream(), stopping),
                CopyAsync(target.GetStream(), service.GetStream(), stopping));
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
        }
    }

    private async Task CopyAsync(NetworkStream from, NetworkStream to, CancellationToken stopping)
    {
        var buffer = new byte[16 * 1024];
        while (await from.ReadAsync(buffer, stopping) is > 0 and var read)
        {
            await _flowing.Task.WaitAsync(stopping);
            await to.WriteAsync(buffer.AsMemory(0, read), stopping);
        }
    }
}
