using System.Diagnostics.Metrics;

namespace Orders.Api.Metrics;

public sealed class BusinessMetrics
{
    private readonly Counter<long> _created;
    private readonly Histogram<double> _duration;
    private long _inFlight;

    public BusinessMetrics(IMeterFactory factory)
    {
        var meter = factory.Create("Orders.Api");
        _created = meter.CreateCounter<long>("orders.created", "order");
        _duration = meter.CreateHistogram<double>("orders.operation.duration", "ms");
        meter.CreateObservableGauge("orders.operations.in_flight", () => Interlocked.Read(ref _inFlight), "operation");
    }

    public IDisposable Track(string operation)
    {
        Interlocked.Increment(ref _inFlight);
        return new Measurement(operation, this);
    }

    public void OrderCreated() => _created.Add(1);

    private sealed class Measurement(string operation, BusinessMetrics owner) : IDisposable
    {
        private readonly long _started = System.Diagnostics.Stopwatch.GetTimestamp();
        public void Dispose()
        {
            owner._duration.Record(System.Diagnostics.Stopwatch.GetElapsedTime(_started).TotalMilliseconds,
                new KeyValuePair<string, object?>("operation", operation));
            Interlocked.Decrement(ref owner._inFlight);
        }
    }
}
