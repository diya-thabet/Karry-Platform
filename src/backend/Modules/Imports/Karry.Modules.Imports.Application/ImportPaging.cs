using System.Globalization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Imports.Application;

/// <summary>The pages of the import lists: how many to read, after which, and the cursor of the next.</summary>
internal static class ImportPaging
{
    public static int? Limit(int? limit) => limit switch
    {
        null => ImportJobProblems.DefaultLimit,
        >= 1 and <= ImportJobProblems.MaxLimit => limit,
        _ => null,
    };

    /// <summary>The page of a list ordered by ID, newest first.</summary>
    public static Result<(Guid? Before, int Take)> Before(string? cursor, int? limit)
    {
        if (Limit(limit) is not { } take)
        {
            return ImportJobProblems.LimitInvalid;
        }

        if (cursor is null)
        {
            return ((Guid?)null, take);
        }

        return Guid.TryParse(cursor, out var before) ? ((Guid?)before, take) : ImportJobProblems.CursorInvalid;
    }

    public static Result<(int After, int Take)> Of(string? cursor, int? limit)
    {
        var after = 0;
        if (cursor is not null && !int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out after))
        {
            return ImportJobProblems.CursorInvalid;
        }

        return Limit(limit) is { } take ? (after, take) : ImportJobProblems.LimitInvalid;
    }

    public static ImportPage<T> Page<T>(IReadOnlyList<T> items, int take, Func<T, string> cursorOf) =>
        items.Count > take ? new ImportPage<T>([.. items.Take(take)], cursorOf(items[take - 1])) : new ImportPage<T>(items, null);
}
