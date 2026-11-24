using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Accounts;

namespace TutorObservations.Tests.Accounts;

public class BulkAccountParserTests
{
    [Fact]
    public void Comma_lines_with_roles_written_any_way()
    {
        var parsed = BulkAccountParser.Parse(
            "Jordan Lee, jlee@kent.edu, PA\nSam Ortiz, sortiz@kent.edu, graduate assistant\nAna Ruiz, aruiz@kent.edu, Dept Head",
            Roles.ProgramAssistant);

        Assert.Null(parsed.Error);
        Assert.Equal(
            [("Jordan Lee", "jlee@kent.edu", Roles.ProgramAssistant), ("Sam Ortiz", "sortiz@kent.edu", Roles.GraduateAssistant), ("Ana Ruiz", "aruiz@kent.edu", Roles.DepartmentHead)],
            parsed.Rows.Select(r => (r.DisplayName, r.Email, r.Role)));
        Assert.All(parsed.Rows, r => Assert.True(r.Ok));
    }

    [Fact]
    public void An_excel_paste_is_tab_separated_and_its_header_row_is_skipped()
    {
        var parsed = BulkAccountParser.Parse("Name\tEmail\tRole\r\nLee, Jordan\tjlee@kent.edu\tPA\r\n", Roles.ProgramAssistant);

        var row = Assert.Single(parsed.Rows);
        Assert.Equal((2, "Lee, Jordan", "jlee@kent.edu"), (row.Line, row.DisplayName, row.Email));
    }

    [Fact]
    public void A_header_row_after_blank_lines_is_still_skipped() =>
        Assert.Equal(4, Assert.Single(BulkAccountParser.Parse("\n\nName, Email\nJordan Lee, jlee@kent.edu", Roles.ProgramAssistant).Rows).Line);

    [Fact]
    public void A_missing_role_uses_the_default() =>
        Assert.Equal(Roles.GraduateAssistant,
            Assert.Single(BulkAccountParser.Parse("Sam Ortiz, sortiz@kent.edu", Roles.GraduateAssistant).Rows).Role);

    [Fact]
    public void A_quoted_name_may_hold_a_comma() =>
        Assert.Equal("Lee, Jordan",
            Assert.Single(BulkAccountParser.Parse("\"Lee, Jordan\", jlee@kent.edu, PA", Roles.ProgramAssistant).Rows).DisplayName);

    [Fact]
    public void Each_line_says_what_is_wrong_with_it()
    {
        var parsed = BulkAccountParser.Parse(
            """
            Jordan Lee, jlee@kent.edu, PA
            , nobody@kent.edu, PA
            Sam Ortiz, not-an-email, PA
            Ana Ruiz, aruiz@kent.edu, Admin
            Jordan Again, JLEE@kent.edu, PA
            Extra Cells, extra@kent.edu, PA, oops
            """,
            Roles.ProgramAssistant);

        Assert.Null(parsed.Error);
        Assert.Equal(
            [
                [],
                ["Name is missing"],
                ["Email is not valid"],
                ["Unknown role \"Admin\": use PA, GA or Dept Head"],
                ["Same email as line 1"],
                ["Too many columns: expected Name, Email, Role"],
            ],
            parsed.Rows.Select(r => r.Problems.ToArray()));
    }

    [Fact]
    public void Blank_lines_are_ignored_and_keep_line_numbers_right()
    {
        var parsed = BulkAccountParser.Parse("\nJordan Lee, jlee@kent.edu\n\n", Roles.ProgramAssistant);
        Assert.Equal(2, Assert.Single(parsed.Rows).Line);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n  ")]
    [InlineData(null)]
    public void Nothing_pasted_is_an_error(string? text) =>
        Assert.Equal("Paste at least one line: Name, Email, Role.", BulkAccountParser.Parse(text, Roles.ProgramAssistant).Error);

    [Fact]
    public void Too_many_lines_is_an_error()
    {
        var text = string.Join("\n", Enumerable.Range(1, BulkAccountParser.MaxRows + 1).Select(i => $"Person {i}, p{i}@kent.edu"));
        var parsed = BulkAccountParser.Parse(text, Roles.ProgramAssistant);
        Assert.Equal($"Add at most {BulkAccountParser.MaxRows} accounts at a time.", parsed.Error);
        Assert.Empty(parsed.Rows);
    }

    [Fact]
    public void An_unknown_default_role_is_an_error() =>
        Assert.Equal("Choose a valid default role.", BulkAccountParser.Parse("Jordan Lee, jlee@kent.edu", "Admin").Error);

    [Fact]
    public void A_cell_spanning_lines_keeps_later_line_numbers_right_and_is_flagged()
    {
        var parsed = BulkAccountParser.Parse("\"Jordan\nLee\", jlee@kent.edu, PA\nSam Ortiz, sortiz@kent.edu, PA", Roles.ProgramAssistant);
        Assert.Equal([1, 3], parsed.Rows.Select(r => r.Line));
        Assert.False(parsed.Rows[0].Ok);
        Assert.True(parsed.Rows[1].Ok);
    }

    [Fact]
    public void An_unclosed_quote_is_flagged_instead_of_swallowing_the_rest_silently()
    {
        var parsed = BulkAccountParser.Parse("Robert \"Bob Smith, bob@kent.edu, PA\nAna Ruiz, aruiz@kent.edu, PA", Roles.ProgramAssistant);
        var row = Assert.Single(parsed.Rows);
        Assert.Contains(row.Problems, p => p.Contains("not closed"));
    }

    [Theory]
    [InlineData("jordan lee@kent.edu")]
    [InlineData("q@kent.edu;")]
    [InlineData("mailto:z@kent.edu")]
    [InlineData("x@y")]
    [InlineData("j\u200B@kent.edu")]
    public void Emails_Identity_would_refuse_are_caught_here(string email) =>
        Assert.Equal(["Email is not valid"],
            Assert.Single(BulkAccountParser.Parse($"Jordan Lee, {email}, PA", Roles.ProgramAssistant).Rows).Problems);

    [Fact]
    public void A_name_and_address_in_the_email_cell_gets_its_own_message() =>
        Assert.Equal(["Write the email on its own, without a name or <>"],
            Assert.Single(BulkAccountParser.Parse("Jane Doe, Jane <jane@kent.edu>, PA", Roles.ProgramAssistant).Rows).Problems);

    [Fact]
    public void The_allowed_email_characters_can_be_passed_in() =>
        Assert.Equal(["Email is not valid"],
            Assert.Single(BulkAccountParser.Parse("Jordan Lee, jlee@kent.edu, PA", Roles.ProgramAssistant, "abc@.").Rows).Problems);

    [Fact]
    public void The_delimiter_comes_from_the_first_line_only()
    {
        var parsed = BulkAccountParser.Parse("Jordan Lee, jlee@kent.edu, PA\n\tSam Ortiz, sortiz@kent.edu, PA", Roles.ProgramAssistant);
        Assert.Equal(2, parsed.Rows.Count);
        Assert.All(parsed.Rows, r => Assert.True(r.Ok));
    }

    [Fact]
    public void Semicolon_separated_lines_are_read()
    {
        var row = Assert.Single(BulkAccountParser.Parse("Jordan Lee;jlee@kent.edu;PA", Roles.ProgramAssistant).Rows);
        Assert.True(row.Ok);
    }

    [Fact]
    public void A_line_with_one_cell_says_how_the_line_should_look() =>
        Assert.Equal(["Expected Name, Email, Role separated by commas or tabs"],
            Assert.Single(BulkAccountParser.Parse("Jordan Lee jlee@kent.edu PA", Roles.ProgramAssistant).Rows).Problems);

    [Fact]
    public void Name_and_email_the_wrong_way_round_is_called_out() =>
        Assert.Equal(["Name and email look swapped: expected Name, Email, Role"],
            Assert.Single(BulkAccountParser.Parse("jlee@kent.edu, Jordan Lee, PA", Roles.ProgramAssistant).Rows).Problems);

    [Fact]
    public void A_header_is_recognised_by_column_words_not_just_the_word_name() =>
        Assert.Equal(2, Assert.Single(BulkAccountParser.Parse("Tutor, Email, Role\nJ Lee, j@kent.edu", Roles.ProgramAssistant).Rows).Line);

    [Fact]
    public void A_person_whose_name_contains_name_is_not_mistaken_for_a_header()
    {
        var parsed = BulkAccountParser.Parse("Nameeta Patel, , PA\nJ Lee, j@kent.edu", Roles.ProgramAssistant);
        Assert.Equal(2, parsed.Rows.Count);
        Assert.Equal(["Email is missing"], parsed.Rows[0].Problems);
    }

    [Fact]
    public void A_byte_order_mark_and_zero_width_spaces_are_ignored() =>
        Assert.Equal("Jordan Lee",
            Assert.Single(BulkAccountParser.Parse("\uFEFFJordan Lee\u200B, jlee@kent.edu", Roles.ProgramAssistant).Rows).DisplayName);
}
