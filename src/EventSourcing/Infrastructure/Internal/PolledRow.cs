using System.Collections.Generic;
using System.Threading;

namespace EventSourcing.Infrastructure.Internal;

/// <summary>One stored event read by a poll.</summary>
/// <param name="Position">Position of the stored event.</param>
/// <param name="Event">The mapped event, or <c>null</c> if the stored event is corrupted and was skipped.</param>
public readonly record struct PolledRow(long Position, Event? Event);

/// <summary>
/// Reads at most <paramref name="maxCount"/> stored events in ascending position order, starting at
/// <paramref name="fromPositionInclusive"/>.
/// </summary>
public delegate IAsyncEnumerable<PolledRow> PollBatchReader(long fromPositionInclusive, int maxCount, CancellationToken cancellationToken);

public interface IEventBatchSource
{
    IAsyncEnumerable<PolledRow> ReadBatch(long fromPositionInclusive, int maxCount, CancellationToken cancellationToken);
}
