using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>How often a task is done (US-P4-MNT-07 AC1): an amount of use in the machine's meter unit, a number of days, or both; whichever comes first.</summary>
public sealed record PlanInterval
{
    public const string Hours = "hours";

    public const string Kilometres = "km";

    public const decimal MaxUse = 1_000_000m;

    public const int MaxDays = 3650;

    /// <summary>Use between two rounds, in <see cref="Unit"/>.</summary>
    public decimal? Use { get; init; }

    /// <summary><see cref="Hours"/> or <see cref="Kilometres"/>: a meter kind of the registry.</summary>
    public string? Unit { get; init; }

    public int? Days { get; init; }

    /// <summary>Whether the use part counts on a machine whose meter is of this kind.</summary>
    public bool CountsUseOn(string? meterKind) => Use is not null && Unit == meterKind;

    public bool IsValid() =>
        (Use is not null || Days is not null)
        && (Use is null || (Use is > 0 and <= MaxUse && Unit is Hours or Kilometres))
        && (Days is null || Days is > 0 and <= MaxDays);
}

/// <summary>A part of a task's kit: free text and a quantity, until the stock exists (Phase 5).</summary>
public sealed record KitLine(string Name, decimal Quantity);

/// <summary>One task of a plan. Its id is stable: the work orders made from it point at it.</summary>
public sealed record PlanTask
{
    public const int NameMaxLength = 120;

    public const int LineMaxLength = 200;

    public const int MaxLines = 30;

    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required PlanInterval Interval { get; init; }

    public required IReadOnlyList<string> Checklist { get; init; }

    public required IReadOnlyList<KitLine> Kit { get; init; }

    /// <summary>The time the task takes, in minutes; null when not known.</summary>
    public int? EstimatedMinutes { get; init; }

    /// <summary>On a machine's own plan: the task of its type's plan this one replaces on that machine.</summary>
    public Guid? Replaces { get; init; }

    public bool IsValid() => Id != Guid.Empty && Named(Name, NameMaxLength) && Interval.IsValid() && LinesValid() && (EstimatedMinutes is null or > 0 and <= 10_080);

    private bool LinesValid() =>
        Checklist.Count <= MaxLines && Checklist.All(line => Named(line, LineMaxLength))
        && Kit.Count <= MaxLines && Kit.All(line => Named(line.Name, LineMaxLength) && line.Quantity is > 0 and <= 100_000m);

    private static bool Named(string text, int max) => !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= max;
}

/// <summary>The tasks of a plan as a whole.</summary>
public static class PlanTasks
{
    public const int MaxTasks = 30;

    public static readonly Error Invalid = Error.Validation(
        "maintenance.plan_tasks_invalid", $"One to {MaxTasks} tasks, each with a name, an interval in use or in days, and lines of {PlanTask.LineMaxLength} characters at most.");

    public static readonly Error NamesRepeat = Error.Validation("maintenance.plan_task_names_repeat", "Two tasks of a plan cannot have the same name.");

    public static Result<IReadOnlyList<PlanTask>> Checked(IReadOnlyList<PlanTask> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (tasks.Count is 0 or > MaxTasks || !tasks.All(t => t.IsValid()))
        {
            return Invalid;
        }

        var distinct = tasks.Select(t => t.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return distinct == tasks.Count ? Result.Success(tasks) : NamesRepeat;
    }
}
