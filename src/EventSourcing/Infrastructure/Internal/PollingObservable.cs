using System;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EventSourcing.Infrastructure.Internal;

public static class PollingObservable
{
    /// <param name="readBatch">
    /// Called once per poll cycle. It should use its own connection, so a failed read cannot affect later cycles.
    /// </param>
    /// <param name="batchSize">Maximum number of stored events read per poll cycle.</param>
    public static IObservable<Event> Poll(
        Func<Task<long>> getPositionToStartFrom,
        PollBatchReader readBatch,
        int batchSize,
        TimeSpan delayOnError,
        WakeUp wakeUp,
        ILogger? logger)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "Batch size must be positive.");

        return new PollingSource(async (observer, ct) =>
        {
            long? position = null;

            while (!ct.IsCancellationRequested)
            {
                var rowCount = 0;
                try
                {
                    wakeUp.WorkIsScheduled();
                    position ??= await getPositionToStartFrom().ConfigureAwait(false);
                    await foreach (var row in readBatch(position.Value, batchSize, ct).ConfigureAwait(false))
                    {
                        rowCount++;
                        // Advance past every row read, including skipped corrupted events, so they cannot stall the poll.
                        position = row.Position + 1;
                        if (row.Event != null)
                            Publish(observer, row.Event, logger);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogReadFailure(logger, ex, position, delayOnError);
                    if (!await Delay(delayOnError, ct).ConfigureAwait(false))
                        break;
                    continue;
                }

                if (rowCount >= batchSize)
                    continue; // more events are probably waiting, read the next batch right away

                if (!await WaitForSignal(wakeUp, rowCount > 0, ct).ConfigureAwait(false))
                    break;
            }
        });
    }

    // Not Observable.Create: Rx wraps the observer there so that an exception thrown by a subscriber disposes the
    // subscription, which would stop polling for good. Here the loop runs until the subscription is disposed.
    sealed class PollingSource(Func<IObserver<Event>, CancellationToken, Task> run) : IObservable<Event>
    {
        public IDisposable Subscribe(IObserver<Event> observer) =>
            Scheduler.Default.ScheduleAsync((_, ct) => run(observer, ct));
    }

    static void Publish(IObserver<Event> observer, Event @event, ILogger? logger)
    {
        try
        {
            observer.OnNext(@event);
        }
        catch (Exception ex)
        {
            // A failing subscriber is not a read failure: retrying the read would deliver the event again to
            // subscribers that already handled it. Log and continue with the next event.
            var position = @event.Position;
            logger?.LogError(ex, "Event subscriber failed handling event at position {Position}. Continuing with the next event.", position);
        }
    }

    static void LogReadFailure(ILogger? logger, Exception ex, long? position, TimeSpan delayOnError)
    {
        if (logger == null)
            return;

        if (position is { } retryPosition)
            logger.LogError(ex, "Reading events failed. Retrying at position {Position} in {DelayOnError}.", retryPosition, delayOnError);
        else
            logger.LogError(ex, "Getting the position to start polling from failed. Retrying in {DelayOnError}.", delayOnError);
    }

    static async Task<bool> Delay(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    static async Task<bool> WaitForSignal(WakeUp wakeUp, bool wakeMeUpSoon, CancellationToken ct)
    {
        try
        {
            await wakeUp.WaitForSignalOrUntilTimeout(wakeMeUpSoon, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
