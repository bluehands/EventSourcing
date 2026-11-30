using Bluehands.StructuralDiff;

namespace Meetup;

[Diff(typeof(Talk))]
[Diff(typeof(Attendee), MatchBy = nameof(Attendee.Name))] //names are unique per talk, so attendees are matched by name instead of list position
public static partial class TalkComparisons;
