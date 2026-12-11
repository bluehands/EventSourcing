using EventSourcing.Infrastructure.Internal;
using EventSourcing.Persistence.EntityFramework;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EventSourcing.Test;

public class EventReadOrderingTest
{
    [Theory]
    [InlineData(false, 0L)]
    [InlineData(false, 3L)]
    [InlineData(true, 0L)]
    [InlineData(true, 3L)]
    public async Task ReadersReturnEventsInAscendingPositionOrder(bool byStream, long fromPositionInclusive)
    {
        await using var services = CreateServices();
        await SeedEvents(services);
        using var scope = services.CreateScope();
        await ReverseUnorderedReads(scope);
        var store = scope.ServiceProvider.GetRequiredService<IEventStore>();

        var events = new List<Event>();
        var read = byStream
            ? store.ReadEvents(new StreamId("ReadOrdering", "A"), fromPositionInclusive)
            : store.ReadEvents(fromPositionInclusive);
        await foreach (var @event in read)
            events.Add(@event);

        var expected = Enumerable.Range(1, 5).Select(position => (long)position)
            .Where(position => position >= fromPositionInclusive && (!byStream || position % 2 == 1));
        events.Select(e => e.Position).Should().Equal(expected);
    }

    [Fact]
    public async Task PollingDeliversEventsOnceAndInOrderAcrossBatches()
    {
        await using var services = CreateServices();
        await SeedEvents(services);
        using var scope = services.CreateScope();
        await ReverseUnorderedReads(scope);
        var source = scope.ServiceProvider.GetRequiredService<IEventBatchSource>();
        var received = new List<Event>();
        var allReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestedCounts = new List<int>();

        IAsyncEnumerable<PolledRow> ReadBatch(long fromPositionInclusive, int maxCount, CancellationToken cancellationToken)
        {
            requestedCounts.Add(maxCount);
            return source.ReadBatch(fromPositionInclusive, maxCount, cancellationToken);
        }

        var polling = PollingObservable.Poll(
            () => Task.FromResult(0L), ReadBatch, batchSize: 2, TimeSpan.Zero,
            new WakeUp(TimeSpan.Zero, TimeSpan.FromMilliseconds(10), logger: null), logger: null);
        using var subscription = polling.Subscribe(e =>
        {
            received.Add(e);
            if (received.Count == 5) allReceived.TrySetResult();
        }, error => allReceived.TrySetException(error));
        await allReceived.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        // Let further polls run to prove nothing is delivered twice.
        await Task.Delay(50, TestContext.Current.CancellationToken);

        received.Select(e => e.Position).Should().Equal(1L, 2L, 3L, 4L, 5L);
        requestedCounts.Should().OnlyContain(count => count == 2);
    }

    static ServiceProvider CreateServices() => new ServiceCollection()
        .AddEventSourcing(options => options
            .UseInMemoryEventStore()
            .PayloadAssemblies(typeof(EventReadOrderingTest).Assembly))
        .BuildServiceProvider();

    static async Task SeedEvents(ServiceProvider services)
    {
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<EventStoreContext>().Database.EnsureCreatedAsync();
        var store = scope.ServiceProvider.GetRequiredService<IEventStore>();
        // Separate writes establish known positions without relying on within-batch insertion order.
        for (var position = 1; position <= 5; position++)
            await store.WriteEvents([new EntryAdded(position % 2 == 1 ? "A" : "B", $"Event {position}")]);
    }

    static async Task ReverseUnorderedReads(IServiceScope scope)
    {
        var context = scope.ServiceProvider.GetRequiredService<EventStoreContext>();
        // Keep this reader's connection open: the PRAGMA is connection-local.
        await context.Database.OpenConnectionAsync();
        await context.Database.ExecuteSqlRawAsync("PRAGMA reverse_unordered_selects = ON;");
    }

    [SerializableEventPayload("ReadOrdering.EntryAdded")]
    public record EntryAdded(string JournalId, string Text)
        : EventPayload(new StreamId("ReadOrdering", JournalId), "ReadOrdering.EntryAdded");
}
