namespace TutorObservations.Web.Data;

// One filled-in observation form (Observation 1 or 2 for a tutor).
public class ObservationForm
{
    public int Id { get; set; }

    // TutorObservation.Id (the roster row in the grid).
    // TODO: becomes a Tutor table / foreign key once the team decides.
    public int TutorId { get; set; }

    public string? ObserverId { get; set; }      // logged-in user who filled it in
    public string? ObserverName { get; set; }

    public int ObservationNumber { get; set; }   // 1 or 2
    public DateTime? ObservedAt { get; set; }    // date + time
    public string Subject { get; set; } = "";  
    public string Location { get; set; } = "";
    public int? StudentCount { get; set; } //? 
    public bool NametagWorn { get; set; } // ? 

    public string Summary { get; set; } = "";    // ???  session notes / timeline
    public string Status { get; set; } = "Draft";  // Draft or Submitted

    // Post observation meeting
    public DateTime? PostMeetingDate { get; set; }
    public string DidWell { get; set; } = "";
    public string CouldImprove { get; set; } = "";
    public string Goal { get; set; } = "";
    public string ActionStep1 { get; set; } = "";
    public string ActionStep2 { get; set; } = "";

    public List<EvalScore> Scores { get; set; } = new();

    public List<TaskAnswer> Tasks { get; set; } = new();
}

// One rubric row: a category and a rating from 1 to 4.
public class EvalScore
{
    public int Id { get; set; }
    public int ObservationFormId { get; set; }
    public ObservationForm? ObservationForm { get; set; }
    public string Category { get; set; } = "";
    public int? Rating { get; set; }             // 4 = Exceeds ... 1 = Needs to further develop (assumed)
}


public class TaskAnswer
{
    public int Id { get; set; }
    public int ObservationFormId { get; set; }
    public ObservationForm? ObservationForm { get; set; }
    public string Question { get; set; } = "";
    public string? Answer { get; set; }   // "Yes", "No", "N/A"
}