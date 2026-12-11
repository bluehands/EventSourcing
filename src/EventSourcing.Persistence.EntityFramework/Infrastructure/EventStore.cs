using EventSourcing.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EventSourcing.Persistence.EntityFramework.Infrastructure;

class EventStore(EventStoreContext eventStore) : IEventReader<Event>, IEventBatchReader<Event>, IEventWriter<Event>
{
    public IAsyncEnumerable<Event> ReadEvents(StreamId streamId, long? fromPositionInclusive)
    {
        var positionInclusive = fromPositionInclusive ?? 0L;

        return eventStore.Events
            .Where(e => e.StreamType == streamId.StreamType && e.StreamId == streamId.Id && e.Position >= positionInclusive)
            .OrderBy(e => e.Position)
            .AsAsyncEnumerable();
    }

    public IAsyncEnumerable<Event> ReadEvents(long? fromPositionInclusive)
    {
        var positionInclusive = fromPositionInclusive ?? 0L;

        return eventStore.Events
            .Where(e => e.Position >= positionInclusive)
            .OrderBy(e => e.Position)
            .AsAsyncEnumerable();
    }

    public IAsyncEnumerable<Event> ReadEventBatch(long fromPositionInclusive, int maxCount) =>
        eventStore.Events
            .Where(e => e.Position >= fromPositionInclusive)
            .OrderBy(e => e.Position)
            .Take(maxCount)
            .AsAsyncEnumerable();

    public async Task WriteEvents(IEnumerable<Event> payloads)
    {
        try
        {
            await eventStore.Events.AddRangeAsync(payloads);
            await eventStore.SaveChangesAsync();
        }
        catch
        {
            // This context is dedicated to event persistence: abandon all pending changes
            // so a later write cannot implicitly retry a failed operation.
            var pendingEntries = eventStore.ChangeTracker.Entries()
                .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .ToArray();
            foreach (var entry in pendingEntries)
                entry.State = EntityState.Detached;
            throw;
        }
    }
}
