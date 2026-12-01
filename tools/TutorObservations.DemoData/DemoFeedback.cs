using TutorObservations.Web.Data;

namespace TutorObservations.DemoData;

// What an observer writes on the form, made up from short phrases that fit the ratings: the strongest
// rubric rows give "did well", the weakest gives "could do better", the goal and the action steps.
// Everything here is invented; nothing comes from real evaluations.
internal static class DemoFeedback
{
    // One entry per RubricData.Rows row, in the same order.
    private static readonly string[][] Strengths =
    [
        ["Helped the tutee sketch a study plan for the next exam.", "Encouraged the tutee to try the next step on their own before helping."],
        ["Used \"I do, we do, you do\" well and let the tutee finish the last problem alone.", "Modeled the first problem out loud, then handed the pencil over."],
        ["Asked open-ended questions like \"what would happen if...\" instead of giving answers.", "Checked understanding by asking the tutee to explain the step back."],
        ["Gave the tutee time to think before stepping in.", "Picked up quickly on the tutee's frustration and slowed down."],
        ["Paraphrased the tutee's question before answering, which caught a misunderstanding early.", "Reflected the tutee's worry about the exam back to them and reassured them."],
        ["Switched to a diagram when the first explanation didn't click.", "Adjusted the pace to the tutee's level without being asked."],
        ["Asked what the tutee was struggling with before opening the homework.", "Noticed the real gap was an earlier topic and went back to it."],
        ["Warm and encouraging; the tutee was visibly more confident by the end.", "Built easy rapport and made the tutee comfortable asking questions."],
    ];

    private static readonly string[][] Improvements =
    [
        ["Could point the tutee to practice resources to use on their own.", "Didn't talk about how the tutee would study before the exam."],
        ["Gave away the answer to the second problem instead of letting the tutee work it out.", "Did most of the writing; the tutee mostly watched."],
        ["Leaned on \"does that make sense?\" Try asking the tutee to explain the step instead.", "Most questions were yes/no ones."],
        ["Jumped in a couple of times while the tutee was still thinking out loud.", "Looked at the laptop a lot while the tutee was talking."],
        ["Moved on before confirming the tutee understood the question.", "Could summarize what the tutee said before answering."],
        ["Repeated the same explanation when a different approach might have helped.", "Stayed with the textbook method even when the tutee was lost."],
        ["Started on the homework without asking what the tutee needed most.", "Assumed the tutee's problem rather than asking about it."],
        ["A quick check-in at the start would help build rapport.", "Could encourage the tutee more when they get something right."],
    ];

    private static readonly (string Goal, string Step1, string Step2)[][] Goals =
    [
        [("Leave every session with a short plan for what the tutee does next on their own.", "Ask the tutee to name one thing to practice before the next visit.", "Point to one resource (notes, a video, practice set) at the end."),
         ("Help tutees become more independent learners.", "Ask the tutee to try a step before offering help.", "End with the tutee summarizing what to study next.")],
        [("Let the tutee do more of the work using \"you do\".", "Hand the pencil to the tutee for at least one full problem.", "Count to five before offering a hint.")],
        [("Ask more open-ended questions.", "Replace \"does that make sense?\" with \"how would you explain this step?\"", "Plan two why/how questions before the session.")],
        [("Use wait time and listen fully before responding.", "Wait for the tutee to finish thinking before stepping in.", "Keep the laptop closed while the tutee is talking.")],
        [("Confirm understanding by paraphrasing before answering.", "Restate the tutee's question in your own words first.", "Check \"did I get that right?\" before explaining.")],
        [("Have a second way to explain each key idea.", "Prepare one visual and one worked example for common topics.", "Ask the tutee which way works better for them.")],
        [("Find out what the tutee needs before starting.", "Open with \"what would make today a good session for you?\"", "Ask what they've already tried before explaining.")],
        [("Build rapport early in the session.", "Spend the first minute on a quick check-in.", "Point out one thing the tutee did well during the session.")],
    ];

    // {0} is the tutor's first name, {1} "tutee" or "tutees".
    private static readonly string[] Openings =
    [
        "{0} started by asking what they had already tried.",
        "{0} asked what they wanted to get out of the session.",
        "{0} had the {1} walk through their class notes first.",
        "{0} opened by checking which problems were due soonest.",
    ];

    private static readonly string[] Middles =
    [
        "They worked through two practice problems together, then the {1} tried a third on their own.",
        "{0} sketched a diagram on the whiteboard and asked the {1} to explain each part back.",
        "They went back over an earlier topic first, then returned to the homework.",
        "The {1} did most of the writing while {0} asked guiding questions.",
        "{0} worked one example out loud, then they did the next one together.",
    ];

    private static readonly string[] Closings =
    [
        "The session ended with a quick recap and a plan for the next visit.",
        "Near the end the {1} booked another session for next week.",
        "It ran a few minutes over while they finished the last problem.",
        "They wrapped up by listing what to review before the exam.",
    ];

    private static readonly Dictionary<string, string[]> Topics = new()
    {
        ["MATH"] = ["factoring quadratics", "limits", "related rates", "systems of equations", "exponential functions"],
        ["CHEM"] = ["stoichiometry", "balancing redox equations", "gas laws", "Lewis structures", "limiting reagents"],
        ["BSCI"] = ["cellular respiration", "mitosis and meiosis", "Mendelian genetics", "enzyme activity"],
        ["PHY"] = ["free-body diagrams", "projectile motion", "Newton's second law", "work and energy"],
        ["ECON"] = ["supply and demand shifts", "elasticity", "marginal cost", "GDP calculations"],
        ["STAT"] = ["hypothesis testing", "confidence intervals", "z-scores", "reading regression output"],
        ["ACCT"] = ["journal entries", "adjusting entries", "the accounting equation", "depreciation"],
        ["PSYC"] = ["research methods", "classical and operant conditioning", "models of memory"],
    };

    public static DemoForm Submitted(Random rng, DemoObservationRow observation, double skill, string? previousGoal, DateTime latest)
    {
        var form = Basics(rng, observation);
        form.Submitted = true;
        for (var i = 0; i < form.Ratings.Length; i++)
        {
            form.Ratings[i] = Rating(rng, skill);
        }
        for (var i = 0; i < form.Tasks.Length; i++)
        {
            form.Tasks[i] = Task(rng, i);
        }

        // Strongest rows first, weakest last; ties broken at random so not every form leads the same way.
        var order = Enumerable.Range(0, form.Ratings.Length).OrderByDescending(i => form.Ratings[i]).ThenBy(_ => rng.Next()).ToList();
        var (best, next, weakest) = (order[0], order[1], order[^1]);

        var didWell = new List<string>();
        if (previousGoal is not null && rng.Next(2) == 0)
        {
            didWell.Add($"Clear progress on last time's goal: \"{previousGoal}\"");
        }
        didWell.Add(Pick(rng, Strengths[best]));
        didWell.Add(Pick(rng, Strengths[next]));
        form.DidWell = string.Join(" ", didWell);
        form.CouldImprove = Pick(rng, Improvements[weakest]);
        (form.Goal, form.ActionStep1, form.ActionStep2) = Pick(rng, Goals[weakest]);

        // The post-meeting with the tutor: one to three weekdays later, never after `latest`.
        var post = observation.StartsAt.Date;
        for (var days = 1 + rng.Next(3); days > 0 && post < latest.Date;)
        {
            post = post.AddDays(1);
            if (post.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days--;
        }
        form.PostMeetingDate = post;

        // Submitted after the post-meeting, in the afternoon or evening.
        var savedAt = post.AddHours(15).AddMinutes(rng.Next(300));
        form.SavedAt = savedAt > observation.StartsAt.AddHours(1) ? savedAt : observation.StartsAt.AddHours(1 + rng.Next(3));
        return form;
    }

    // Started right after the observation: the basics, some ratings and tasks, little feedback yet.
    public static DemoForm Draft(Random rng, DemoObservationRow observation, double skill)
    {
        var form = Basics(rng, observation);
        var rated = 3 + rng.Next(4);
        for (var i = 0; i < rated; i++)
        {
            form.Ratings[i] = Rating(rng, skill);
        }
        for (var i = 0; i < 5; i++)
        {
            form.Tasks[i] = Task(rng, i);
        }
        if (rng.Next(2) == 0)
        {
            form.DidWell = Pick(rng, Strengths[rng.Next(Strengths.Length)]);
        }
        form.SavedAt = observation.StartsAt.AddHours(1 + rng.Next(3)).AddMinutes(rng.Next(60));
        return form;
    }

    // The form as it was before a correction: one or two things differ from `form`.
    public static DemoForm EarlierVersion(Random rng, DemoForm form)
    {
        var before = form.Clone();
        var kinds = new List<int> { 0, 1, 2, 3, 4 }.OrderBy(_ => rng.Next()).Take(1 + rng.Next(2));
        foreach (var kind in kinds)
        {
            switch (kind)
            {
                case 0:   // a rating that was changed
                    var rated = Enumerable.Range(0, form.Ratings.Length).Where(i => form.Ratings[i] is not null).ToList();
                    var row = rated[rng.Next(rated.Count)];
                    var now = form.Ratings[row]!.Value;
                    before.Ratings[row] = now switch { 4 => 3, 1 => 2, _ => rng.Next(2) == 0 ? now + 1 : now - 1 };
                    break;
                case 1:   // "did well" had one sentence fewer at first
                    var last = Strengths.SelectMany(s => s).FirstOrDefault(s => form.DidWell.Length > s.Length && form.DidWell.EndsWith(s, StringComparison.Ordinal));
                    before.DidWell = last is null ? form.DidWell + " Kept the session on track." : form.DidWell[..^last.Length].TrimEnd();
                    break;
                case 2:   // the wrong location at first
                    before.Location = DemoRoster.Locations.Where(l => l != form.Location).ElementAt(rng.Next(DemoRoster.Locations.Count - 1));
                    break;
                case 3:   // miscounted students
                    before.StudentCount = (form.StudentCount ?? 1) + 1;
                    break;
                default:  // a different goal at first
                    before.Goal = Goals.SelectMany(g => g).Select(g => g.Goal).Where(g => g != form.Goal).OrderBy(_ => rng.Next()).First();
                    break;
            }
        }
        return before;
    }

    private static DemoForm Basics(Random rng, DemoObservationRow observation)
    {
        var students = rng.Next(100) switch { < 75 => 1, < 93 => 2, _ => 3 };
        var tutorFirst = observation.Tutor.FirstName;
        var prefix = observation.Course.Split(' ')[0];
        var topic = Topics.TryGetValue(prefix, out var topics) ? topics[rng.Next(topics.Length)] : "their coursework";
        var (who, tutee) = students switch { 1 => ("The tutee", "tutee"), 2 => ("Two tutees", "tutees"), _ => ("Three tutees", "tutees") };

        return new DemoForm
        {
            Subject = observation.Course,
            Location = observation.Location,
            StudentCount = students,
            NametagWorn = rng.Next(100) < 88,
            Summary = $"{who} came in for help with {topic} for {observation.Course}. "
                + string.Format(Pick(rng, Openings), tutorFirst, tutee) + " "
                + string.Format(Pick(rng, Middles), tutorFirst, tutee) + " "
                + string.Format(Pick(rng, Closings), tutorFirst, tutee),
        };
    }

    // 4 = Exceeds, 3 = Meets, 2 = Approaching, 1 = Needs to further develop.
    private static int Rating(Random rng, double skill) =>
        Math.Clamp((int)Math.Round(skill + (rng.NextDouble() - 0.5) * 1.4), 1, 4);

    // Mostly "Yes". Referrals often don't apply, and the next session isn't always booked.
    private static string Task(Random rng, int index)
    {
        var roll = rng.Next(100);
        return index switch
        {
            6 => roll < 60 ? "Yes" : roll < 75 ? "No" : "N/A",
            5 => roll < 75 ? "Yes" : roll < 95 ? "No" : "N/A",
            _ => roll < 84 ? "Yes" : roll < 95 ? "No" : "N/A",
        };
    }

    private static T Pick<T>(Random rng, T[] items) => items[rng.Next(items.Length)];
}
