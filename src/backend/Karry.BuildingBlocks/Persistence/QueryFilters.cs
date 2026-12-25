using System.Linq.Expressions;

namespace Karry.BuildingBlocks.Persistence;

/// <summary>Optional criteria of a search: a condition applies only when its value is given.</summary>
public static class QueryFilters
{
    public static IQueryable<T> WhereGiven<T, TValue>(this IQueryable<T> rows, TValue? value, Func<TValue, Expression<Func<T, bool>>> condition)
        where TValue : struct
    {
        ArgumentNullException.ThrowIfNull(condition);
        return value is { } given ? rows.Where(condition(given)) : rows;
    }

    public static IQueryable<T> WhereGiven<T, TValue>(this IQueryable<T> rows, TValue? value, Func<TValue, Expression<Func<T, bool>>> condition)
        where TValue : class
    {
        ArgumentNullException.ThrowIfNull(condition);
        return value is { } given ? rows.Where(condition(given)) : rows;
    }
}
