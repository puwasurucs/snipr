using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace Snipr.Tests;

/// <summary>Reads one metric of one service. Listeners see the whole process, where other tests run their own services.</summary>
public sealed class MetricReader : IDisposable
{
    private readonly MeterListener _listener = new();

    public MetricReader(IServiceProvider services, string name, Action<double, Dictionary<string, object?>> onValue)
    {
        var meters = services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Name == name && instrument.Meter.Scope == meters)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) => onValue(value, new(tags.ToArray())));
        _listener.SetMeasurementEventCallback<double>((_, value, tags, _) => onValue(value, new(tags.ToArray())));
        _listener.Start();
    }

    public void Observe() => _listener.RecordObservableInstruments();

    public void Dispose() => _listener.Dispose();
}
