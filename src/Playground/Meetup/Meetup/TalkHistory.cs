using System.Collections.Immutable;
using System.Reactive.Linq;
using Bluehands.StructuralDiff;
using EventSourcing.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Meetup;

public record TalkChange(string Path, DifferenceKind Kind, string? OldValue, string? NewValue);

public record TalkHistoryEntry(long Position, DateTimeOffset Timestamp, string EventType, IReadOnlyList<TalkChange> Changes);

public record TalkDiff(string TalkId, string? Title, TalkHistoryEntry Entry);

//The event states the intent, the diff shows what actually changed in the read model. History is kept in memory and
//recomputed on every replay.
public class TalkHistory(TalksProjection talks, ILogger<TalkHistory> logger) : IInitializer<BeforeEventReplay>, IDisposable
{
	IDisposable? _subscription;
	ImmutableDictionary<string, ImmutableList<TalkHistoryEntry>> _history = ImmutableDictionary<string, ImmutableList<TalkHistoryEntry>>.Empty;

	public IObservable<TalkDiff> Diffs { get; } = CreateDiffs(talks, logger);

	//Diffs never throw because of data. Where a collection or subtype cannot be compared precisely, a fallback is used and logged.
	static IObservable<TalkDiff> CreateDiffs(TalksProjection talks, ILogger logger)
	{
		var settings = new DiffSettings([])
		{
			OnFallback = f => logger.LogWarning("Diff fallback {Reason} at {Path}: {Message}", f.Reason, f.Path, f.Message)
		};
		return talks.Changes.SelectMany(change => ToTalkDiff(change, settings));
	}

	public IReadOnlyList<TalkHistoryEntry> GetHistory(string talkId) =>
		_history.TryGetValue(talkId, out var entries) ? entries : [];

	static IEnumerable<TalkDiff> ToTalkDiff((Talks previous, Talks state, EventSourcing.Event @event) change, DiffSettings settings)
	{
		if (change.@event.Payload is not ITalkEvent talkEvent) yield break;

		var old = change.previous.TalksById.GetValueOrDefault(talkEvent.TalkId);
		var @new = change.state.TalksById.GetValueOrDefault(talkEvent.TalkId);
		if (!old.HasDifferences(@new, settings)) yield break;

		var changes = old.Diff(@new, settings: settings)
			.Select(d => new TalkChange(
				d.PropertyPath.ToString() is { Length: > 0 } path ? path : "(talk)",
				d.Kind,
				Format(d.OldValue),
				Format(d.NewValue)))
			.ToList();

		var entry = new TalkHistoryEntry(change.@event.Position, change.@event.Timestamp, change.@event.Payload.GetType().Name, changes);
		yield return new(talkEvent.TalkId, (@new ?? old)?.Title, entry);
	}

	static string? Format(object? value) => value switch
	{
		null => null,
		Attendee a => a.IsOnWaitList ? $"{a.Name} (wait list)" : a.Name,
		Talk t => t.Title,
		_ => value.ToString()
	};

	//Events start flowing in the EventReplayStarting phase, so subscribing before replay also captures replayed events.
	public Task Initialize()
	{
		_subscription = Diffs.Subscribe(diff => _history = _history.SetItem(diff.TalkId,
			_history.GetValueOrDefault(diff.TalkId, ImmutableList<TalkHistoryEntry>.Empty).Add(diff.Entry)));
		return Task.CompletedTask;
	}

	public void Dispose() => _subscription?.Dispose();
}
