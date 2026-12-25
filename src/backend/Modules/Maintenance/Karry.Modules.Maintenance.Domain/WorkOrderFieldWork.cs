namespace Karry.Modules.Maintenance.Domain;

public sealed partial class WorkOrder
{
    /// <summary>
    /// A mechanic's work from the tablet, added to what the work order holds: the first report starts it, the lines done are
    /// added, the labour of one person and the parts of one name are summed, and a signed completion completes it. Never
    /// "sets" a state: a work order that moved on is left as it is, and the flags say why. It started and was completed when
    /// the signed report says, not when the tablet found a network: the downtime and the next round count from there.
    /// </summary>
    public IReadOnlyList<string> Receive(Doer by, FieldWork work)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(work);
        if (Status is not (WorkOrderStatus.Scheduled or WorkOrderStatus.InProgress))
        {
            return [FieldReportFlags.WorkOrderNotOpen];
        }

        var merged = new WorkReport
        {
            DoneTasks = [.. Tasks.Select((task, at) => (task, at)).Where(t => t.task.Done).Select(t => t.at).Union(work.DoneTasks).Order()],
            Labour = [.. Labour.Concat(work.Labour).GroupBy(l => l.Mechanic).Select(g => new LabourLine(g.Key, g.Sum(l => l.Hours)))],
            Parts = [.. Parts.Concat(work.Parts).GroupBy(p => p.Name.Trim()).Select(g => new PartLine(g.Key, g.Sum(p => p.Quantity)))],
        };
        if (!Reportable(merged))
        {
            return [FieldReportFlags.ReportInvalid];
        }

        var now = by.Clock.GetUtcNow();
        if (Status == WorkOrderStatus.Scheduled && !Take(by, new WorkStep("start", null, null) { At = Within(work.StartedAt, RequestedAt, now) }).IsSuccess)
        {
            return [FieldReportFlags.ReportInvalid];
        }

        Report(by, merged);
        return work.Complete && !Take(by, new WorkStep("complete", null, null) { At = Within(work.SignedAt, StartedAt ?? RequestedAt, now) }).IsSuccess
            ? [FieldReportFlags.TasksOpen]
            : [];
    }

    /// <summary>A tablet's time, never before what it follows nor after it was received.</summary>
    private static DateTimeOffset Within(DateTimeOffset at, DateTimeOffset earliest, DateTimeOffset latest) =>
        at > latest ? latest : at < earliest ? earliest : at;
}
