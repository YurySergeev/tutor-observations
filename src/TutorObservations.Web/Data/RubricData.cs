namespace TutorObservations.Web.Data;

public record RubricRow(string Category, string Codes, string Exceeds, string Meets, string Approaching, string Needs);

public static class RubricData
{
    public static readonly string[] Tasks =
    {
        "Make sure to “Start Appt” after their tutee(s) check in?",
        "Remind tutee(s) about tutoring policies and expectations?",
        "Set a tutee driven agenda? (F2-O1)",
        "Recap the session?",
        "Discuss plans for the next session?",
        "Ensure the tutee(s) scheduled their next session(s)?",
        "Refer tutee(s) to other ASC and campus resources?",
        "Complete the Appointment Report after their tutee leaves?"
    };

    public static readonly RubricRow[] Rows =
    {
        new("Independent Learning", "(F1-L1) (F2-O2)",
            "Tutor helps tutee(s) create study plan and/or promotes a growth mindset, encouraging independent thinking",
            "Tutor assesses tutee(s) current level of knowledge and starts from there",
            "Tutor attempts to assess tutee(s) current level of knowledge but does not implement it",
            "Tutor does not assess tutee’s current level of knowledge or starts from a level beyond their understanding."),

        new("Modeling Problem Solving", "(F1-L1) (F2-O2)",
            "Tutor helps tutee(s) find answers and models the learning process instead of giving direct answers to ensure tutees can complete work independently using ALL work methods “I do”, “We do”, “You do”, emphasizing in “You do”",
            "Tutor gives few direct answers. Employs two or three of the learning process methods of “I do”, “We do”, “You do”, but does not implement much “You do”",
            "Tutor attempts to not give direct answers but gives some. Employs one or two of the learning process methods of “I do”, “We do”, “You do”, doing mostly “I do”, and some “We do”",
            "Tutor mostly gives direct answers to the tutee(s). Does not employ any of the learning process methods of “I do”, “We do”, “You do”"),

        new("Question Asking Strategies", "(F1-L1)",
            "Tutor asks all or almost entirely open-ended questions at appropriate Bloom’s levels to check for concept understanding; may be some close-ended questions",
            "Tutor asks primarily open-ended questions and sometimes relies on close-ended questions to move the conversation",
            "Tutor asks a proportional combination of open and close-ended questions to check for concept understanding",
            "Tutor asks all or mostly close-ended questions (e.g., does that make sense?), overly complex questions, and/or asking little to no questions at all (like lecturing)"),

        new("Active Listening: Sensing & Processing", "(F1-L1)",
            "Tutor shows evidence of deep sensing and processing, including signs of listening (verbal & nonverbal), understanding of the tutees(s) emotions, and using silence/wait time.",
            "Tutor shows some level of sensing and processing, including signs of listening (verbal & nonverbal), understanding of the tutees(s) emotions, and using silence/wait time.",
            "Tutor shows little signs of sensing and processing, including signs of listening (verbal & nonverbal), understanding of the tutees(s) emotions, and using silence/wait time.",
            "Tutor shows no signs of sensing and processing, like disengaging, and/or consistently interrupts the tutee(s) leading to misunderstanding their needs."),

        new("Active Listening: Responding", "(F1-L1)",
            "Tutor shows strong comprehension by paraphrasing and reflecting the message back to tutee(s), thoroughly validating their thoughts and feelings.",
            "Tutor attempts and somewhat succeeds in comprehension of the tutees(s) thoughts and feelings through paraphrasing and/or reflecting.",
            "Tutor attempts but does not succeed in comprehension of the tutees(s) thoughts and feelings through paraphrasing and/or reflecting.",
            "Tutor response indicates a lack of comprehension and assumption of what the tutee(s) thinks and feels, leading to a misunderstanding in their needs."),

        new("Individualization", "(F1-L1) (F1-L2) (F2-O1)",
            "Tutors collaborates with tutee(s) to effectively meet their needs and makes creative adjustments to do so",
            "Tutor makes adjustments as needed to meet tutee(s) needs and preferences",
            "Tutor makes a few adjustments to meet tutee(s) needs and preferences",
            "Tutor makes no effort to use strategies that would benefit the tutee"),

        new("Assisting in Identifying Needs", "(F1-L1) (F1-L3) (F2-O1)",
            "Tutor assesses tutee(s) individual needs, recognizes them, and validates it with the tutee(s)",
            "Tutor assesses tutee(s) individual needs but does not fully confirm with tutee(s)",
            "Tutor makes some effort to assess tutee(s) individual needs but is incorrect",
            "Tutor has no awareness of individual tutee needs and does not attempt to assess them"),

        new("Supportive Environment", "(F1-L1)",
            "Tutor fosters a positive, inclusive environment, encouraging tutees(s) to be active and has strong rapport with them",
            "Tutor encourages tutee(s) to be active in the session and attempts to build rapport with the tutee(s)",
            "Tutor provides little encouragement to tutees and/or has some attempts to build rapport with the tutee(s)",
            "Tutor provides no encouragement to tutees and/or lacks interest in getting to know them")
    };
}