using System.Threading.Channels;

namespace HotelBooking.Notifications.Internal;

// Process-local, deliberately non-durable P10 queue. No retries or real mail traffic.
public sealed class QueuedNotificationSender : INotificationSender, IAsyncDisposable
{
    private readonly Channel<Confirmation> jobs;
    private readonly INotificationSender sender;
    private readonly object gate = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Task[] workers;
    private long accepted, rejected, completed;
    private int queued;
    private bool closed;
    private Task? closeTask;

    public QueuedNotificationSender(INotificationSender sender, int capacity = 10, int workers = 1)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        this.sender = sender;
        jobs = Channel.CreateBounded<Confirmation>(new BoundedChannelOptions(capacity)
        {
            // With TryWrite, Wait means false when full; drop modes can report a lost job as accepted.
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = workers == 1,
            AllowSynchronousContinuations = false
        });
        this.workers = Enumerable.Range(0, workers).Select(_ => Task.Run(DrainAsync)).ToArray();
    }

    public void SendConfirmation(Confirmation confirmation)
    {
        lock (gate)
        {
            if (!closed && jobs.Writer.TryWrite(confirmation))
            {
                accepted++;
                queued++;
            }
            else
                rejected++;
        }
    }

    public NotificationCounts Counts()
    {
        lock (gate)
            return new(accepted, rejected, completed, queued);
    }

    public Task CloseAsync(bool drain = true)
    {
        lock (gate)
        {
            if (closeTask is not null)
                return closeTask;
            closed = true; // Stop accepting first, including concurrent offers during shutdown.
            jobs.Writer.TryComplete();
            if (!drain)
                stopping.Cancel();
            return closeTask = Task.WhenAll(workers);
        }
    }

    private async Task DrainAsync()
    {
        try
        {
            while (await jobs.Reader.WaitToReadAsync(stopping.Token))
            {
                Confirmation confirmation;
                lock (gate)
                {
                    if (stopping.IsCancellationRequested)
                        return;
                    if (!jobs.Reader.TryRead(out confirmation!))
                        continue;
                    queued--;
                }
                try
                {
                    sender.SendConfirmation(confirmation);
                    lock (gate)
                        completed++;
                }
                catch (Exception)
                {
                    // No retry in P10. A failed attempt stays accepted but never completed.
                    // While idle, the accepted-completed gap exposes the loss. Keep worker alive.
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync() => await CloseAsync();
}
