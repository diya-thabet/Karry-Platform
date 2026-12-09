using Karry.Modules.Fuel.Domain;

namespace Karry.Modules.Fuel.Tests;

/// <summary>A calibration table as a spreadsheet saves it (US-P3-FUEL-01 AC1).</summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class CalibrationCsvTests
{
    [Fact]
    public void English_and_French_spreadsheets_give_the_same_table()
    {
        string[] files =
        [
            "0,0\n12.5,1234.56",
            "dip_cm,litres\r\n0,0\r\n12.5,1234.56\r\n",
            "﻿Hauteur (cm);Volume (L)\r\n0;0\r\n12,5;1 234,56\r\n\r\n",
            "0;0\n12,5;1 234,56",
            "0\t0\n12,5\t1 234,56",
        ];

        foreach (var file in files)
        {
            CalibrationCsv.Read(file).Value.Points.Should().Equal(new CalibrationPoint(0m, 0m), new CalibrationPoint(12.5m, 1234.56m));
        }
    }

    [Fact]
    public void What_is_not_a_table_is_refused_never_rounded_or_skipped()
    {
        (string File, string Code)[] cases =
        [
            ("", "fuel.calibration_csv_empty"),
            ("dip,litres", "fuel.calibration_csv_empty"),
            ("0,0\n10,100,5", "fuel.calibration_csv_line"),
            ("0,0\n-1,100", "fuel.calibration_csv_line"),
            ("0,0\nten,100", "fuel.calibration_csv_line"),
            ("0,0\n12.55,100", "fuel.calibration_value"),
            ("0,0", "fuel.calibration_points"),
            ("10,100\n10,200", "fuel.calibration_not_increasing"),
            (string.Join('\n', Enumerable.Range(0, CalibrationTable.MaxPoints + 5).Select(i => $"{i},{i}")), "fuel.calibration_points"),
        ];

        foreach (var (file, code) in cases)
        {
            CalibrationCsv.Read(file).Error!.Code.Should().Be(code, file);
        }
    }
}
