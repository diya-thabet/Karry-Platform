using System.Runtime.CompilerServices;
using Karry.Modules.FieldOps.Domain;

namespace Karry.Modules.FieldOps.Application;

/// <summary>Reads everything a search finds, a page at a time, newest entry first: a sum must never stop at one page.</summary>
public static class EntryPages
{
    public static async IAsyncEnumerable<IReadOnlyList<ShiftEntryVersion>> PagesAsync(
        this IShiftEntryReader reader, EntryQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IReadOnlyList<ShiftEntryVersion> page;
        do
        {
            page = await reader.SearchAsync(query, cancellationToken).ConfigureAwait(false);
            if (page.Count > 0)
            {
                yield return page;
                query = query with { After = page[^1].RootId };
            }
        }
        while (page.Count == query.Take);
    }
}
