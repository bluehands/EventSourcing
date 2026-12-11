using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using EventSourcing.Infrastructure;
using EventSourcing.Infrastructure.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EventSourcing;

public interface IAllowPollingEventStreamBuilder;

public static class PollingEventStreamDefaults
{
    public static readonly TimeSpan MinWaitTime = TimeSpan.Zero;
    public static readonly TimeSpan MaxWaitTime = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan DelayOnError = TimeSpan.FromSeconds(1);
    public const int BatchSize = 5000;
}

public static class PollingEventStreamExtensions
{
    /// <param name="batchSize">Maximum number of events read per poll. Defaults to <see cref="PollingEventStreamDefaults.BatchSize"/>.</param>
    public static TBuilder UsePollingEventStream<TBuilder>(this TBuilder builder, TimeSpan minWaitTime,
        TimeSpan maxWaitTime, Func<Task<long>>? getPositionToStartFrom = null, TimeSpan? delayOnError = null, int? batchSize = null)
        where TBuilder : IAllowPollingEventStreamBuilder, IEventSourcingExtensionsBuilderInfrastructure =>
        builder.WithOption<TBuilder, PollingEventStreamOptionsExtension>(_ => new(
            MinWaitTime: minWaitTime,
            MaxWaitTime: maxWaitTime,
            DelayOnError: delayOnError,
            GetPositionToStartFrom: getPositionToStartFrom)
        {
            BatchSize = batchSize
        });

    public static TBuilder UsePollingEventStream<TBuilder>(this TBuilder builder, Func<Task<long>> getPositionToStartFrom)
        where TBuilder : IAllowPollingEventStreamBuilder, IEventSourcingExtensionsBuilderInfrastructure =>
        builder.WithOption<TBuilder, PollingEventStreamOptionsExtension>(_ => new(
            MinWaitTime: null,
            MaxWaitTime: null,
            DelayOnError: null,
            GetPositionToStartFrom: getPositionToStartFrom)
        );

    public static TBuilder UsePollingEventStream<TBuilder>(this TBuilder builder) 
        where TBuilder : IAllowPollingEventStreamBuilder, IEventSourcingExtensionsBuilderInfrastructure =>
        builder.WithOption<TBuilder, PollingEventStreamOptionsExtension>(e => e);
}

public record PollingEventStreamOptionsExtension(
    TimeSpan? MinWaitTime,
    TimeSpan? MaxWaitTime,
    TimeSpan? DelayOnError,
    Func<Task<long>>? GetPositionToStartFrom) : IEventStreamOptionsExtension
{
    public PollingEventStreamOptionsExtension()
        : this(
            MinWaitTime: null,
            MaxWaitTime: null,
            DelayOnError: null,
            GetPositionToStartFrom: null)
    {
    }

    public int? BatchSize { get; init; }

    public void SetDefaults(EventSourcingOptionsBuilder builder)
    {
    }

    public void ApplyServices(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton(sp => new WakeUp(MinWaitTime ?? PollingEventStreamDefaults.MinWaitTime, MaxWaitTime ?? PollingEventStreamDefaults.MaxWaitTime, sp.GetService<ILogger<WakeUp>>()));
        serviceCollection.AddSingleton(sp => BuildPollingEventStream(sp, GetPositionToStartFrom ?? (() => Task.FromResult(0L)), DelayOnError ?? PollingEventStreamDefaults.DelayOnError, BatchSize ?? PollingEventStreamDefaults.BatchSize));
        serviceCollection.AddSingleton<IObservable<Event>>(sp => sp.GetRequiredService<EventStream<Event>>());
    }

    public void AddDefaultServices(IServiceCollection serviceCollection, EventSourcingOptions eventSourcingOptions)
    {
    }

    static EventStream<Event> BuildPollingEventStream(IServiceProvider provider, Func<Task<long>> getPositionToStartFrom, TimeSpan delayOnError, int batchSize)
    {
        var wakeUp = provider.GetRequiredService<WakeUp>();

        var events = PollingObservable.Poll(
            getPositionToStartFrom,
            (fromPositionInclusive, maxCount, cancellationToken) => ReadBatchInOwnScope(provider, fromPositionInclusive, maxCount, cancellationToken),
            batchSize,
            delayOnError,
            wakeUp,
            provider.GetService<ILogger<EventStream<Event>>>()
        );

        return new(events);
    }

    // Every poll cycle gets its own scope and therefore its own connection. A connection left in a broken state by a
    // failed read is released with its scope instead of failing every later poll.
    static async IAsyncEnumerable<PolledRow> ReadBatchInOwnScope(IServiceProvider provider, long fromPositionInclusive, int maxCount,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var scope = provider.CreateAsyncScope();
        var source = scope.ServiceProvider.GetRequiredService<IEventBatchSource>();
        await foreach (var row in source.ReadBatch(fromPositionInclusive, maxCount, cancellationToken).ConfigureAwait(false))
            yield return row;
    }
}
