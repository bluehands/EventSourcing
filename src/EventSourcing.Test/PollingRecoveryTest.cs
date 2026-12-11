using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Runtime.CompilerServices;
using EventSourcing.Infrastructure;
using EventSourcing.Infrastructure.Internal;
using EventSourcing.Persistence.EntityFramework;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using EFEvent = EventSourcing.Persistence.EntityFramework.Event;

namespace EventSourcing.Test;

public class PollingRecoveryTest
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ReadFailureThatLeavesTheConnectionBrokenDoesNotStopPolling()
    {
        var poisoning = new PoisoningState();
        await using var services = CreateServices(
            options => options.UsePollingEventStream(TimeSpan.Zero, TimeSpan.FromMilliseconds(20), delayOnError: TimeSpan.FromMilliseconds(10)),
            services => services
                .RemoveAll<IEventBatchSource>()
                .AddScoped<IEventBatchSource>(sp => new PoisoningBatchSource(
                    ActivatorUtilities.CreateInstance<EventStore<EFEvent, string>>(sp), poisoning)));
        await CreateDatabase(services);
        var received = Subscribe(services, expectedCount: 2);
        services.GetRequiredService<EventStream<Event>>().Start();

        using (var scope = services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IEventStore>().WriteEvents([new Entry("1"), new Entry("2")]);

        var events = await received.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        events.Select(e => ((Entry)e.Payload).Text).Should().Equal("1", "2");
        poisoning.Failed.Should().BeTrue();
    }

    [Fact]
    public async Task FailingSubscriberDoesNotInterruptDeliveryOrDelayPolling()
    {
        var rows = Enumerable.Range(1, 3).Select(i => new PolledRow(i, NewEvent(i))).ToArray();
        var polling = PollingObservable.Poll(
            () => Task.FromResult(1L), (from, max, _) => Rows(rows.Where(r => r.Position >= from).Take(max)),
            batchSize: 10, delayOnError: TimeSpan.FromHours(1),
            new WakeUp(TimeSpan.Zero, TimeSpan.FromMilliseconds(10), logger: null), logger: null);

        // Both subscribers share one poll, like subscribers of EventStream, so the failure happens inside the poll loop.
        var shared = polling.Publish();
        var received = new List<long>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var failing = shared.Subscribe(e =>
        {
            if (e.Position == 1) throw new InvalidOperationException("Subscriber failed");
        });
        using var subscription = shared.Subscribe(e =>
        {
            received.Add(e.Position);
            if (e.Position == 3) done.TrySetResult();
        });
        using var connection = shared.Connect();

        // An hour-long error delay would fail the timeout if the subscriber failure were treated as a read failure.
        await done.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        // The subscriber registered after the failing one misses the event the failure happened on, nothing else.
        received.Should().Equal(2L, 3L);
    }

    [Fact]
    public async Task FullBatchesAreReadWithoutWaiting()
    {
        var rows = Enumerable.Range(1, 5).Select(i => new PolledRow(i, NewEvent(i))).ToArray();
        var requests = new List<(long From, int Max)>();
        var polling = PollingObservable.Poll(
            () => Task.FromResult(1L),
            (from, max, _) =>
            {
                requests.Add((from, max));
                return Rows(rows.Where(r => r.Position >= from).Take(max));
            },
            batchSize: 2, delayOnError: TimeSpan.FromHours(1),
            // A partial batch would wait an hour; only full batches may continue right away.
            new WakeUp(TimeSpan.FromHours(1), TimeSpan.FromHours(1), logger: null), logger: null);

        var events = await polling.Take(5).ToList().ToTask().WaitAsync(Timeout, TestContext.Current.CancellationToken);

        events.Select(e => e.Position).Should().Equal(1L, 2L, 3L, 4L, 5L);
        requests.Should().Equal((1L, 2), (3L, 2), (5L, 2));
    }

    [Fact]
    public async Task ReaderWithoutBatchSupportIsStoppedAfterBatchSize()
    {
        await using var services = CreateServices(
            configureServices: services => services
                .RemoveAll<IEventReader<EFEvent>>()
                .AddSingleton<IEventReader<EFEvent>, EndlessReader>());
        using var scope = services.CreateScope();
        var source = scope.ServiceProvider.GetRequiredService<IEventBatchSource>();

        var rows = new List<PolledRow>();
        await foreach (var row in source.ReadBatch(10, 3, TestContext.Current.CancellationToken))
            rows.Add(row);

        rows.Select(r => r.Position).Should().Equal(10L, 11L, 12L);
        rows.Should().OnlyContain(r => r.Event == null, "the endless reader's events have no known payload type");
    }

    static ServiceProvider CreateServices(
        Action<Persistence.EntityFramework.Sqlite.Infrastructure.InMemoryEventStoreOptionsBuilder>? inMemoryOptions = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var services = new ServiceCollection()
            .AddEventSourcing(options => options
                .UseInMemoryEventStore(inMemoryOptions)
                .PayloadAssemblies(typeof(PollingRecoveryTest).Assembly));
        configureServices?.Invoke(services);
        return services.BuildServiceProvider();
    }

    static async Task CreateDatabase(ServiceProvider services)
    {
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<EventStoreContext>().Database.EnsureCreatedAsync();
    }

    static Task<IList<Event>> Subscribe(ServiceProvider services, int expectedCount) =>
        services.GetRequiredService<IObservable<Event>>().Take(expectedCount).ToList().ToTask();

    static Event NewEvent(long position) => new Event<Entry>(position, DateTimeOffset.UtcNow, new Entry(position.ToString()));

    static async IAsyncEnumerable<PolledRow> Rows(IEnumerable<PolledRow> rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }

    sealed class PoisoningState
    {
        public bool Failed { get; set; }
    }

    // Models a connection left with a command still marked as running: after the first failed read, every later read
    // on the same instance fails as well. Polling only recovers if it gets a new instance for the next cycle.
    sealed class PoisoningBatchSource(IEventBatchSource inner, PoisoningState state) : IEventBatchSource
    {
        bool _poisoned;

        public async IAsyncEnumerable<PolledRow> ReadBatch(long fromPositionInclusive, int maxCount,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (_poisoned)
                throw new InvalidOperationException("A command is already in progress.");

            var rows = 0;
            await foreach (var row in inner.ReadBatch(fromPositionInclusive, maxCount, cancellationToken))
            {
                if (!state.Failed && ++rows == 2)
                {
                    state.Failed = true;
                    _poisoned = true;
                    throw new InvalidOperationException("Read failed in the middle of a result.");
                }
                yield return row;
            }
        }
    }

    sealed class EndlessReader : IEventReader<EFEvent>
    {
        public IAsyncEnumerable<EFEvent> ReadEvents(StreamId streamId, long? fromPositionInclusive) => ReadEvents(fromPositionInclusive);

        public async IAsyncEnumerable<EFEvent> ReadEvents(long? fromPositionInclusive)
        {
            for (var position = fromPositionInclusive ?? 0; ; position++)
            {
                await Task.Yield();
                yield return new(position, "Unknown", "A", "Unknown.Event", "{}", DateTimeOffset.UtcNow);
            }
        }
    }

    [SerializableEventPayload("PollingRecovery.Entry")]
    public record Entry(string Text) : EventPayload(new StreamId("PollingRecovery", "A"), "PollingRecovery.Entry");
}
