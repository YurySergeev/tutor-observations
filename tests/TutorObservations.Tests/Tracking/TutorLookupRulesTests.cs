using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

// The two narrowing steps the Statistics page adds on top of the grid filters.
public class TutorLookupRulesTests
{
    private static readonly DateTime Sep10 = new(2026, 9, 10);
    private static readonly DateTime Oct20 = new(2026, 10, 20);

    private static TutorRow Row(string last, string first, string user, string? status = null,
        DateTime? o1 = null, DateTime? o2 = null) =>
        new() { LastName = last, FirstName = first, User = user, Status = status, Observ1 = o1, Observ2 = o2 };

    private static readonly TutorRow[] Roster =
    [
        Row("Adamou", "Zara", "zadamou", ObservationRules.StatusNew),
        Row("Okafor", "Dami", "dokafor1", o1: Sep10),
        Row("Lindqvist", "Ada", "alindqvi", o1: Sep10, o2: Oct20),
        Row("Mononym", "", "mmononym", ObservationRules.StatusNew, o1: Sep10),
        Row("Helper", "Hana", "hhelper", ObservationRules.StatusPa, o1: Sep10, o2: Oct20),
        Row("Assist", "Pia", "passist", ObservationRules.StatusPa),
    ];

    private static string[] Found(string? text) =>
        ObservationRules.Search(text, Roster).Select(t => t.LastName).ToArray();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_search_text_keeps_everyone(string? text) =>
        Assert.Equal(Roster.Length, Found(text).Length);

    [Fact]
    public void Search_matches_part_of_a_last_name_first_name_or_username_in_any_case()
    {
        Assert.Equal(["Adamou"], Found("adam"));
        Assert.Equal(["Okafor"], Found("DAMI"));
        Assert.Equal(["Lindqvist"], Found("alindq"));
        Assert.Equal(["Okafor"], Found("  okafor1  "));
        // "ada" is in Adamou, in the username zadamou and in the first name Ada.
        Assert.Equal(["Adamou", "Lindqvist"], Found("ada"));
        Assert.Empty(Found("nobody"));
    }

    [Fact]
    public void Search_matches_the_name_as_the_grid_writes_it()
    {
        Assert.Equal(["Okafor"], Found("Okafor, D"));
        Assert.Equal(["Mononym"], Found("mononym"));
    }

    [Fact]
    public void Search_matches_the_name_as_people_say_it()
    {
        Assert.Equal(["Okafor"], Found("dami okafor"));
        Assert.Equal(["Lindqvist"], Found("Ada Lind"));
    }

    [Theory]
    [InlineData(0, new[] { "Adamou" })]
    [InlineData(1, new[] { "Okafor", "Mononym" })]
    [InlineData(2, new[] { "Lindqvist" })]
    public void Tutors_are_narrowed_to_an_exact_number_of_observations_without_the_pas(int done, string[] expected) =>
        Assert.Equal(expected, ObservationRules.WithCompleted(done, Roster).Select(t => t.LastName));

    [Fact]
    public void No_number_keeps_everyone_including_the_pas() =>
        Assert.Equal(Roster.Length, ObservationRules.WithCompleted(null, Roster).Count());

    [Fact]
    public void The_progress_cells_of_the_statistics_page_are_a_filter_plus_a_number()
    {
        var newTutors = ObservationRules.Apply(ObservationRules.NewAll, Roster, Oct20);

        Assert.Equal(["Adamou"], ObservationRules.WithCompleted(0, newTutors).Select(t => t.LastName));
        Assert.Equal(["Mononym"], ObservationRules.WithCompleted(1, newTutors).Select(t => t.LastName));
        Assert.Empty(ObservationRules.WithCompleted(2, newTutors));
    }
}
