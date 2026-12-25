using Karry.BuildingBlocks.Imports;
using Karry.SharedKernel.Results;

namespace Karry.BuildingBlocks.UnitTests;

/// <summary>
/// The shared reading of import rows (ADR-0027): an empty cell reads as nothing, a cell that does not read is an issue on
/// that cell, and the planner plans only rows without an issue whose key is not repeated.
/// </summary>
public sealed class ImportRowReaderTests
{
    private static readonly Error Unknown = Error.Validation("test.unknown", "Unknown.");

    private static ImportRow Row(int number, params (string Column, string? Text)[] cells) =>
        new(number, cells.Select((c, i) => (c.Column, Cell: new ImportCell($"{(char)('A' + i)}{number}", c.Text))).ToDictionary(c => c.Column, c => c.Cell));

    [Fact]
    public void Empty_cells_read_as_nothing_and_bad_ones_are_issues_on_their_cell()
    {
        var reader = new RowReader(Row(2, ("year", "2019"), ("count", "deux"), ("on", "2026-02-30"), ("rate", "1,5"), ("empty", null)));

        reader.WholeNumber("year").Should().Be(2019);
        reader.WholeNumber("count").Should().BeNull();
        reader.Date("on").Should().BeNull();
        reader.Number("rate").Should().Be(1.5m);
        reader.Number("empty").Should().BeNull();

        reader.Issues.Select(i => (i.Column, i.Cell, i.Code)).Should().Equal(("count", "B2", ImportCodes.NumberInvalid), ("on", "C2", ImportCodes.DateInvalid));
        reader.HasIssueOn("count").Should().BeTrue();
        reader.HasIssueOn("year").Should().BeFalse();
    }

    [Fact]
    public void Required_cells_rules_and_lookups_add_the_modules_own_errors()
    {
        var columns = new[] { new ImportColumn("code", "Code", "Code") { Required = true }, new ImportColumn("site", "Site", "Site") { Required = true } };
        var reader = new RowReader(Row(3, ("code", "bad code"), ("site", " nord "), ("other", "SUD")));
        var sites = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { ["NORD"] = Guid.Empty };

        reader.Required(columns);
        reader.Text("code", text => text == "GOOD" ? (Result<string>)text : Unknown).Should().BeNull();
        reader.Lookup("site", sites, Unknown).Should().Be(Guid.Empty, "codes are trimmed and compared as the dictionary says");
        reader.Lookup("other", sites, Unknown).Should().BeNull();
        reader.Value("other", text => text.Length > 10 ? (Result<int>)1 : Unknown).Should().BeNull();

        reader.Issues.Select(i => (i.Column, i.Code)).Should().Equal(("code", "test.unknown"), ("other", "test.unknown"), ("other", "test.unknown"));
    }

    [Fact]
    public void The_planner_plans_rows_without_issues_and_marks_a_repeated_key_on_each_of_its_rows()
    {
        var rows = new[] { Row(2, ("code", "A")), Row(3, ("code", "B")), Row(4, ("code", "a")), Row(5, ("code", "C")) };
        var planner = new ImportPlanner(rows, "code", r => r["code"]?.ToUpperInvariant());

        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            reader.AddIf(row.Number == 3, "code", Unknown);
            if (planner.Accept(reader))
            {
                planner.Plan(row, row["code"]!, changed: row.Number == 5);
            }
        }

        planner.FileIssue(Unknown);
        var validation = planner.Validation;
        validation.Issues.Select(i => (i.Row, i.Code)).Should().BeEquivalentTo(
            [(2, ImportCodes.KeyDuplicate), (4, ImportCodes.KeyDuplicate), (3, "test.unknown"), (0, "test.unknown")]);
        validation.Plans.Should().Equal(new ImportRowPlan(5, "C", ImportAction.Update));
        validation.HasErrors.Should().BeTrue();
    }

    [Fact]
    public void A_row_refused_after_reading_has_no_plan()
    {
        var row = Row(2, ("reading", "10"));
        var planner = new ImportPlanner([row], "reading", _ => null);

        planner.Accept(new RowReader(row)).Should().BeTrue();
        planner.Refuse(row, "reading", Unknown);

        planner.Validation.Plans.Should().BeEmpty();
        planner.Validation.Issues.Should().ContainSingle().Which.Cell.Should().Be("A2");
    }
}
