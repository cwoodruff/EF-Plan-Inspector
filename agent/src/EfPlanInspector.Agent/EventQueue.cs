using System.Threading.Channels;

namespace EfPlanInspector.Agent;

/// <summary>
/// Bounded queue between the app's threads and the sender. Writers never block: when the queue is full the
/// oldest item is dropped and counted, so the app pays nothing for a slow or stuck plugin.
/// </summary>
internal sealed class EventQueue<T>
{
    private readonly Channel<T> _channel;
    private readonly int _capacity;
    private readonly object _gate = new();
    private long _dropped;

    public EventQueue(int capacity)
    {
        _capacity = capacity;
        _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public long Dropped => Interlocked.Read(ref _dropped);

    public ChannelReader<T> Reader => _channel.Reader;

    public void Enqueue(T item)
    {
        lock (_gate)
        {
            if (_channel.Reader.Count >= _capacity)
                Interlocked.Increment(ref _dropped);
            _channel.Writer.TryWrite(item);
        }
    }

    public void Complete() => _channel.Writer.TryComplete();
}
