using EventSourcing.Commands;

namespace Meetup;

public record NewUserGroupTalk(string Title, int MaxAttendees) : Command
{
	public string TalkId { get; } = Guid.NewGuid().ToString();
}

public class NewUserGroupTalkCommandProcessor : SynchronousCommandProcessor<NewUserGroupTalk>
{
	public override EventSourcing.Commands.ProcessingResult<Error> ProcessSync(NewUserGroupTalk command)
	{
		var userGroupTalkAdded = new UserGroupTalkAdded(command.TalkId, command.Title, command.MaxAttendees);
        return ProcessingResult.Ok(userGroupTalkAdded);
	}
}

public record RegisterAttendee(string TalkId, string Name, string MailAddress) : Command;

public class RegisterAttendeeCommandProcessor(TalksProjection talks) : SynchronousCommandProcessor<RegisterAttendee>
{
	public override EventSourcing.Commands.ProcessingResult<Error> ProcessSync(RegisterAttendee command)
    {
        var @event =
            from talk in talks.Current.TalksById.Get(command.TalkId)
            from validRegistration in talk.Validate(RegistrationOk)
            select (
                new AttendeeRegistered(command.TalkId, command.Name, command.MailAddress, DateTimeOffset.Now),
                $"Attendee '{command.Name}' registered for talk '{talk.Title}'"
            );

		return @event.ToProcessingResult();

		IEnumerable<Error> RegistrationOk(Talk talk)
		{
			if (talk.Attendees.Any(a => a.Name == command.Name))
				yield return Error.Conflict($"{command.Name} already registered.");
		}
	}
}

public record CancelRegistration(string TalkId, string Name) : Command;

public class CancelRegistrationCommandProcessor(TalksProjection talks) : SynchronousCommandProcessor<CancelRegistration>
{
	public override EventSourcing.Commands.ProcessingResult<Error> ProcessSync(CancelRegistration command)
	{
		var @event =
			from talk in talks.Current.TalksById.Get(command.TalkId)
			from registered in talk.Validate(IsRegistered)
			select (
				new AttendeeCancelled(command.TalkId, command.Name, DateTimeOffset.Now),
				$"Registration of '{command.Name}' for talk '{talk.Title}' cancelled"
			);

		return @event.ToProcessingResult();

		IEnumerable<Error> IsRegistered(Talk talk)
		{
			if (talk.Attendees.All(a => a.Name != command.Name))
				yield return Error.NotFound($"{command.Name} is not registered.");
		}
	}
}

public record UpdateTalk(string TalkId, string Title, int MaxAttendees) : Command;

public class UpdateTalkCommandProcessor(TalksProjection talks) : SynchronousCommandProcessor<UpdateTalk>
{
	public override EventSourcing.Commands.ProcessingResult<Error> ProcessSync(UpdateTalk command)
	{
		var @event =
			from talk in talks.Current.TalksById.Get(command.TalkId)
			from valid in talk.Validate(UpdateOk)
			select (
				new TalkUpdated(command.TalkId, command.Title, command.MaxAttendees),
				$"Talk '{talk.Title}' updated"
			);

		return @event.ToProcessingResult();

		IEnumerable<Error> UpdateOk(Talk _)
		{
			if (string.IsNullOrWhiteSpace(command.Title))
				yield return Error.InvalidInput("Title must not be empty.");
			if (command.MaxAttendees <= 0)
				yield return Error.InvalidInput("MaxAttendees must be greater than 0.");
		}
	}
}

public static class DictionaryExtension
{
	public static Result<TValue> Get<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> dict, TKey key)
	{
		if (!dict.TryGetValue(key, out var value))
			return Result.Error<TValue>(Error.NotFound($"{typeof(TValue).Name} with key {key} not found"));
		return value;
	}
}