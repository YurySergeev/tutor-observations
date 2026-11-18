namespace TutorObservations.Web.Components.Undo;

// One chance to undo. A new instance is a new offer, so the link restarts its timer.
public sealed record UndoOffer(int Id, string? Message = null, int Status = 0);
