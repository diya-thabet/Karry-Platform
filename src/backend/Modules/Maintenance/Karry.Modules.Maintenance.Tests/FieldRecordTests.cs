using System.Text.Json;
using Karry.Modules.Maintenance.Application;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>
/// The records the field app builds (<c>maintenanceRecords.ts</c>, same literals in its tests) are the ones the strict
/// readers take: a mismatch would make the tablet sign a record the server refuses for good.
/// </summary>
public sealed class FieldRecordTests
{
    private static readonly string Photo = "sha256:" + new string('e', 64);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void The_breakdown_the_field_app_builds_is_read()
    {
        var record = BreakdownRecord.Read(Json($$"""
            {"breakdownId":"0192f0c1-0000-7000-8000-000000000001","assetId":"0192f0c1-0000-7000-8000-000000000a01","description":"Fuite d’huile","machineStopped":true,"reportedAt":"2026-12-16T10:00:00.000Z","photo":"{{Photo}}"}
            """));

        record.Should().NotBeNull();
        record!.MachineStopped.Should().BeTrue();
    }

    [Fact]
    public void The_report_the_field_app_builds_is_read_with_its_hours_and_parts()
    {
        var record = FieldReportRecord.Read(Json($$"""
            {"reportId":"0192f0c1-0000-7000-8000-000000000002","workOrderId":"0192f0c1-0000-7000-8000-00000000e001","at":"2026-12-16T10:00:00.000Z","doneTasks":[0,1],
             "labour":[{"start":"2026-12-16T08:30:00.000Z","end":"2026-12-16T10:00:00.000Z"}],"parts":[{"name":"Flexible","quantity":2},{"name":"Joint","quantity":2.5}],
             "meters":[],"photos":[{"kind":"after","photo":"{{Photo}}"}],"complete":true}
            """));

        record.Should().NotBeNull();
        record!.Work("mourad").Labour.Single().Hours.Should().Be(1.5m);
        record.Parts[1].Quantity.Should().Be(2.5m);
    }

    [Fact]
    public void A_report_with_no_hours_no_parts_and_no_photo_is_read()
    {
        FieldReportRecord.Read(Json("""
            {"reportId":"0192f0c1-0000-7000-8000-000000000002","workOrderId":"0192f0c1-0000-7000-8000-00000000e001","at":"2026-12-16T10:00:00.000Z","doneTasks":[],
             "labour":[],"parts":[],"meters":[],"photos":[],"complete":false}
            """)).Should().NotBeNull();
    }
}
