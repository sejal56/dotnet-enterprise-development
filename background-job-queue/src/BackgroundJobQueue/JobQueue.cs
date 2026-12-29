using System.Threading.Channels;

namespace BackgroundJobQueue;

/// <summary>
/// Thread-safe in-memory queue built on System.Threading.Channels.
/// The channel is bounded, which gives backpressure: when the queue is full,
/// producers wait instead of using unbounded memory.
/// </summary>
public sealed class JobQueue
{
    private readonly Channel<Job> _channel;

    public JobQueue(int capacity = 100)
    {
        _channel = Channel.CreateBounded<Job>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
        });
    }

    public ChannelReader<Job> Reader => _channel.Reader;

    public ValueTask EnqueueAsync(Job job, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(job, ct);

    /// <summary>Signals that no more jobs will be added; workers finish what is queued and stop.</summary>
    public void Complete() => _channel.Writer.TryComplete();
}
