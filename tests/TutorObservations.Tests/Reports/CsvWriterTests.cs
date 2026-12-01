using System.Text;
using TutorObservations.Web.Data.Reports;

namespace TutorObservations.Tests.Reports;

public class CsvWriterTests
{
    private static string Text(params string[][] rows) =>
        Encoding.UTF8.GetString(CsvWriter.Build(rows)).TrimStart('﻿');

    [Fact]
    public void Plain_values_are_joined_with_commas_and_crlf()
    {
        Assert.Equal("a,b\r\nc,d\r\n", Text(["a", "b"], ["c", "d"]));
    }

    [Fact]
    public void A_value_containing_a_comma_is_quoted()
    {
        // The real roster has staff notes like this one.
        Assert.Equal("\"She is quieter, sit close\"\r\n", Text(["She is quieter, sit close"]));
    }

    [Fact]
    public void Quotes_are_doubled_and_the_value_is_quoted()
    {
        Assert.Equal("\"He said \"\"fine\"\"\"\r\n", Text(["He said \"fine\""]));
    }

    [Fact]
    public void A_value_containing_a_newline_stays_in_one_field()
    {
        Assert.Equal("\"line one\nline two\"\r\n", Text(["line one\nline two"]));
    }

    [Fact]
    public void A_value_that_excel_would_run_as_a_formula_is_defused()
    {
        // Staff notes are free text. Excel executes a cell beginning = + - or @, and a leading tab or
        // carriage return can hide one.
        foreach (var dangerous in new[] { "=cmd()", "+1+1", "-1+1", "@SUM(A1)", "\t=cmd()", "\r=cmd()" })
        {
            var field = Text([dangerous]).TrimEnd('\r', '\n');
            Assert.StartsWith("\"'", field);
        }
    }

    [Fact]
    public void The_file_starts_with_a_byte_order_mark_so_excel_reads_it_as_utf8()
    {
        var bytes = CsvWriter.Build([["Zoë"]]);

        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
    }

    [Fact]
    public void Null_and_empty_values_become_empty_fields()
    {
        Assert.Equal("a,,b\r\n", Text(["a", "", "b"]));
    }
}
