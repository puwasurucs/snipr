using System.Net;
using System.Net.Sockets;

namespace Snipr.Tests;

/// <summary>Sits between a service and the database, so that a test can take away its own connection and nobody else's.</summary>
public sealed class DatabaseProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Uri _database;
    private volatile TaskCompletionSource _flowing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DatabaseProxy(string connectionString)
    {
        var address = connectionString["AccountEndpoint=".Length..connectionString.IndexOf(';')];
        _database = new Uri(address);
        _flowing.SetResult();
        _listener.Start();
        ConnectionString = connectionString.Replace(address, $"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
        _ = AcceptAsync();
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

    public ValueTask DisposeAsync()
    {
        Stop();
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = RelayAsync(await _listener.AcceptTcpClientAsync(_stopping.Token));
            }
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
        }
    }

    private async Task RelayAsync(TcpClient client)
    {
        using var service = client;
        using var database = new TcpClient();
        try
        {
            await database.ConnectAsync(_database.Host, _database.Port, _stopping.Token);
            await Task.WhenAny(CopyAsync(service.GetStream(), database.GetStream()), CopyAsync(database.GetStream(), service.GetStream()));
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
        }
    }

    private async Task CopyAsync(NetworkStream from, NetworkStream to)
    {
        var buffer = new byte[16 * 1024];
        while (await from.ReadAsync(buffer, _stopping.Token) is > 0 and var read)
        {
            await _flowing.Task.WaitAsync(_stopping.Token);
            await to.WriteAsync(buffer.AsMemory(0, read), _stopping.Token);
        }
    }
}
