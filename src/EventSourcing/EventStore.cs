using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using EventSourcing.Infrastructure;
using EventSourcing.Infrastructure.Internal;

namespace EventSourcing;

public class EventStore<TDbEvent, TSerializedPayload>(
    IEventReader<TDbEvent> eventReader,
    IEventWriter<TDbEvent> eventWriter,
    IDbEventDescriptor<TDbEvent, TSerializedPayload> eventDescriptor,
    IEventSerializer<TSerializedPayload> payloadSerializer,
    EventPayloadMappers payloadMappers,
    EventFactory eventFactory,
    ICorruptedEventHandler? corruptedEventHandler = null)
    : IEventStore, IEventMapper<TDbEvent>, IEventBatchSource
{
    public IAsyncEnumerable<Event> ReadEvents(long? fromPositionInclusive)
    {
        var dbEvents = eventReader.ReadEvents(fromPositionInclusive);
        return MapFromDbEvents(dbEvents);
    }

    public IAsyncEnumerable<Event> ReadEvents(StreamId streamId, long? fromPositionInclusive)
    {
        var dbEvents = eventReader.ReadEvents(streamId, fromPositionInclusive);
        return MapFromDbEvents(dbEvents);
    }

    public Task WriteEvents(IReadOnlyCollection<IEventPayload> payloads)
    {
        var events = MapToDbEvents(payloads);
        return eventWriter.WriteEvents(events);
    }

    public IEnumerable<TDbEvent> MapToDbEvents(IEnumerable<IEventPayload> payloads) =>
        payloads.Select(payload =>
        {
            var serializablePayload = payloadMappers.MapToSerializablePayload(payload);
            var serializedPayload = payloadSerializer.Serialize(serializablePayload);
            return eventDescriptor.CreateDbEvent(payload.StreamId, payload.EventType, serializedPayload);
        });

    public async IAsyncEnumerable<Event> MapFromDbEvents(IAsyncEnumerable<TDbEvent> dbEvents)
    {
        await foreach (var dbEvent in dbEvents)
        {
            var @event = MapFromDbEvent(dbEvent);
            if (@event != null)
                yield return @event;
        }
    }

    public async IAsyncEnumerable<PolledRow> ReadBatch(long fromPositionInclusive, int maxCount, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (maxCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCount), maxCount, "Batch size must be positive.");

        var dbEvents = eventReader is IEventBatchReader<TDbEvent> batchReader
            ? batchReader.ReadEventBatch(fromPositionInclusive, maxCount)
            : eventReader.ReadEvents(fromPositionInclusive);

        var rowCount = 0;
        await foreach (var dbEvent in dbEvents.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return new(eventDescriptor.GetPosition(dbEvent), MapFromDbEvent(dbEvent));
            if (++rowCount >= maxCount)
                yield break;
        }
    }

    Event? MapFromDbEvent(TDbEvent dbEvent)
    {
        IEventPayload eventPayload;

        var eventType = eventDescriptor.GetEventType(dbEvent);
        var streamId = eventDescriptor.GetStreamId(dbEvent);
        var serializedPayload = eventDescriptor.GetPayload(dbEvent)!;
        var eventPosition = eventDescriptor.GetPosition(dbEvent);
        var timestamp = eventDescriptor.GetTimestamp(dbEvent);

        try
        {
            eventPayload = payloadMappers.MapFromSerializedPayload(streamId, eventType, serializedPayload, payloadSerializer != null
                ? (t, s) => payloadSerializer.Deserialize(t, (TSerializedPayload)s)
                : null);
        }
        catch (Exception e)
        {
            // permanent deserialize / mapping error. 
            var errorPayload = corruptedEventHandler?.OnDeserializeOrMappingError(e, eventPosition, eventType, timestamp, serializedPayload);
            if (errorPayload == null)
                return null;
            eventPayload = errorPayload;
        }

        return eventFactory.EventFromPayload(eventPayload, eventPosition, timestamp);
    }
}