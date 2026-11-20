using TutorObservations.Web.Data;

namespace TutorObservations.Tests.Import;

public class CsvTextTests
{
    [Fact]
    public void Commas_quotes_and_windows_line_endings()
    {
        var rows = CsvText.Parse(new StringReader("a,\"b, c\",\"say \"\"hi\"\"\"\r\nd,e,f"));
        Assert.Equal([["a", "b, c", "say \"hi\""], ["d", "e", "f"]], rows);
    }

    [Fact]
    public void Tabs_when_asked_so_a_comma_inside_a_cell_stays()
    {
        var rows = CsvText.Parse(new StringReader("Lee, Jordan\tjlee@kent.edu\tPA\n"), '\t');
        Assert.Equal([["Lee, Jordan", "jlee@kent.edu", "PA"]], rows);
    }
}
