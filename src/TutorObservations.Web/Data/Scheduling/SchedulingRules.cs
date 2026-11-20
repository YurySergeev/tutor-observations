using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Scheduling;

// What the rules need to know about an appointment, without loading the entity.
public sealed record SessionFacts(int SessionId, DateTime StartsAt, DateTime EndsAt, string Status);

// The person claiming, and the times they are already committed to.
public sealed record ObserverFacts(int ProgramAssistantId, IReadOnlyList<(DateTime Start, DateTime End)> Booked);

public sealed record ClaimDecision(bool Allowed, string? Reason, int ObservationNumber);

// Every rule that decides whether an appointment can be claimed, in one place and with no database
// access, so the calendar and the service can never disagree about what is claimable.
public static class SchedulingRules
{
    public static ClaimDecision CanClaim(
        SessionFacts session,
        TutorRow tutor,
        ObserverFacts observer,
        bool tutorHasLiveObservation,
        bool sessionHasLiveObservation,
        DateTime now)
    {
        if (session.Status != SessionStatus.Scheduled)
        {
            return Deny("This appointment was cancelled.");
        }
        if (session.StartsAt <= now)
        {
            return Deny("This appointment has already started.");
        }
        if (ObservationRules.IsProgramAssistant(tutor))
        {
            return Deny("Program Assistants are not observed.");
        }
        if (tutor.ObsCount >= ObservationRules.RequiredObservations)
        {
            return Deny("This tutor already has both observations.");
        }
        // Session before tutor: when the appointment in front of you is the tutor's live claim,
        // both are true, and "someone is already observing this one" is the useful answer.
        if (sessionHasLiveObservation)
        {
            return Deny("Someone is already observing this appointment.");
        }
        if (tutorHasLiveObservation)
        {
            return Deny("This tutor already has an observation scheduled.");
        }
        if (!ObservationRules.CanBeObservedOn(tutor, session.StartsAt))
        {
            return Deny($"A tutor's observations must be at least {ObservationRules.DaysBetweenObservations} days apart.");
        }
        // Half-open comparison, so back-to-back appointments do not count as a clash.
        if (observer.Booked.Any(b => b.Start < session.EndsAt && session.StartsAt < b.End))
        {
            return Deny("You already have an observation at this time.");
        }

        return new ClaimDecision(true, null, tutor.ObsCount + 1);

        static ClaimDecision Deny(string reason) => new(false, reason, 0);
    }

    // "Up for grabs" is derived, never stored: the appointment is still on and in the future, nobody
    // holds it now, and an observer cancelled a claim on it earlier. Find a Session and the calendar
    // both ask here. Whether this observer may take it is still CanClaim's decision.
    public static bool IsUpForGrabs(
        string sessionStatus,
        DateTime startsAt,
        bool sessionHasLiveObservation,
        bool sessionHasCancelledObservation,
        DateTime now) =>
        sessionStatus == SessionStatus.Scheduled
        && startsAt > now
        && !sessionHasLiveObservation
        && sessionHasCancelledObservation;
}
