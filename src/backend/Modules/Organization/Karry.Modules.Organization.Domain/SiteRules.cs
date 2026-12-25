using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;
using NetTopologySuite.Geometries;
using NodaTime;
using SupportedCurrency = Karry.SharedKernel.Monetary.Currency;

namespace Karry.Modules.Organization.Domain;

/// <summary>A site's details as typed (an API body, an import row), before <see cref="SiteRules.Validate"/> checks them.</summary>
public sealed record SiteFields
{
    public string? Code { get; init; }

    public string? Name { get; init; }

    public string? Type { get; init; }

    public string? AddressLine { get; init; }

    public string? City { get; init; }

    public string? Region { get; init; }

    public string? PostalCode { get; init; }

    public string? Country { get; init; }

    public double Latitude { get; init; } = double.NaN;

    public double Longitude { get; init; } = double.NaN;

    /// <summary>A GeoJSON polygon's rings ([longitude, latitude]), or null for none.</summary>
    public IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>>? Boundary { get; init; }

    public string? TimeZone { get; init; }

    public string? Currency { get; init; }
}

/// <summary>Validation of site input (US-P1-ORG-01 AC1, ADR-0024); every refusal has its own code.</summary>
public static partial class SiteRules
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 120;
    public const int AddressMaxLength = 200;
    public const int MaxBoundaryPoints = 500;

    /// <summary>Largest accepted boundary (km²): far beyond any quarry, small enough to catch a wrong coordinate.</summary>
    public const double MaxBoundaryAreaKm2 = 200;

    public const int Srid = 4326;

    private static readonly GeometryFactory Geometries = new(new PrecisionModel(), Srid);

    private static readonly Dictionary<string, SiteType> Types = new(StringComparer.Ordinal)
    {
        ["quarry"] = SiteType.Quarry,
        ["sand-washing"] = SiteType.SandWashing,
        ["mine"] = SiteType.Mine,
        ["warehouse-only"] = SiteType.WarehouseOnly,
        ["workshop"] = SiteType.Workshop,
    };

    public static IEnumerable<string> TypeCodes => Types.Keys;

    public static string TypeCode(SiteType type) => Types.Single(t => t.Value == type).Key;

    /// <summary>Checks raw input and builds the details; the first field that does not hold names the error (code, name, type, address, location, boundary, time zone, currency).</summary>
    public static Result<SiteDetails> Validate(SiteFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var named = Named(fields);
        if (!named.IsSuccess)
        {
            return named.Error!;
        }

        var address = AddressOf(fields);
        if (!address.IsSuccess)
        {
            return address.Error!;
        }

        if (!IsWithin(fields.Latitude, 90) || !IsWithin(fields.Longitude, 180))
        {
            return Error.Validation("organization.site_location_invalid", "The location needs a latitude (−90 to 90) and a longitude (−180 to 180).");
        }

        var outline = OutlineOf(fields.Boundary);
        if (!outline.IsSuccess)
        {
            return outline.Error!;
        }

        return Settings(fields) is { IsSuccess: false } settings
            ? settings.Error!
            : Details(named.Value, address.Value, fields, outline.Value);
    }

    /// <summary>The site's code (2–20 capitals, digits or dashes), name and type.</summary>
    private static Result<(string Code, string Name, SiteType Type)> Named(SiteFields fields)
    {
        var code = (fields.Code ?? string.Empty).Trim().ToUpperInvariant();
        if (!CodePattern().IsMatch(code))
        {
            return Error.Validation("organization.site_code_invalid", $"A site code is 2–{CodeMaxLength} letters, digits or dashes, e.g. CAR-NORD.");
        }

        if (Text(fields.Name, NameMaxLength) is not { Length: >= 2 } name)
        {
            return Error.Validation("organization.site_name_invalid", $"A site name is 2–{NameMaxLength} characters.");
        }

        if (fields.Type is null || !Types.TryGetValue(fields.Type, out var type))
        {
            return Error.Validation("organization.site_type_invalid", $"The site type must be one of: {string.Join(", ", Types.Keys)}.");
        }

        return (code, name, type);
    }

    /// <summary>A street line, a city and an ISO country code; a region and a postal code when given must fit.</summary>
    private static Result<SiteAddress> AddressOf(SiteFields fields)
    {
        var line = Text(fields.AddressLine, AddressMaxLength);
        var town = Text(fields.City, NameMaxLength);
        var country = (fields.Country ?? string.Empty).Trim().ToUpperInvariant();
        var required = line is { Length: > 0 } && town is { Length: > 0 } && Countries.IsKnown(country);
        var optional = Fits(fields.Region, NameMaxLength) && Fits(fields.PostalCode, 20);
        return required && optional
            ? new SiteAddress(line!, town!, Empty(fields.Region), Empty(fields.PostalCode), country)
            : Error.Validation("organization.site_address_invalid", "The address needs a street line, a city and an ISO country code (e.g. TN).");
    }

    /// <summary>The boundary when one is given.</summary>
    private static Result<Polygon?> OutlineOf(IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>>? boundary)
    {
        if (boundary is null)
        {
            return (Polygon?)null;
        }

        var polygon = Polygon(boundary);
        return polygon.IsSuccess ? polygon.Value : polygon.Error!;
    }

    /// <summary>An IANA time zone, and a supported currency when one is given.</summary>
    private static Result<bool> Settings(SiteFields fields)
    {
        if (fields.TimeZone is null || DateTimeZoneProviders.Tzdb.GetZoneOrNull(fields.TimeZone) is null)
        {
            return Error.Validation("organization.time_zone_unknown", "The time zone must be an IANA name such as Africa/Tunis.");
        }

        return CurrencyOf(fields.Currency) is { } code && !SupportedCurrency.SupportedCodes.Contains(code)
            ? Error.Validation("organization.currency_unsupported", "The currency is not supported.")
            : true;
    }

    private static SiteDetails Details((string Code, string Name, SiteType Type) named, SiteAddress address, SiteFields fields, Polygon? outline) =>
        new(named.Code, named.Name, named.Type, address, Geometries.CreatePoint(new Coordinate(fields.Longitude, fields.Latitude)), outline,
            fields.TimeZone!, CurrencyOf(fields.Currency));

    private static string? CurrencyOf(string? currency) => string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();

    /// <summary>
    /// A boundary is one closed ring (first point = last point) of 4–500 points, valid and simple (no self-intersection),
    /// with coordinates in range and an area of at most <see cref="MaxBoundaryAreaKm2"/>. Holes are not accepted.
    /// </summary>
    public static Result<Polygon> Polygon(IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>> rings)
    {
        ArgumentNullException.ThrowIfNull(rings);
        if (SingleRing(rings) is not { } ring)
        {
            return Error.Validation("organization.boundary_invalid", $"A boundary is one ring of 4–{MaxBoundaryPoints} [longitude, latitude] points.");
        }

        var coordinates = ring.Select(p => new Coordinate(p[0], p[1])).ToArray();
        if (!coordinates[0].Equals2D(coordinates[^1]))
        {
            return Error.Validation("organization.boundary_not_closed", "A boundary must end where it starts.");
        }

        var polygon = Geometries.CreatePolygon(coordinates);
        if (!IsSimpleArea(polygon))
        {
            return Error.Validation("organization.boundary_self_intersecting", "A boundary must not cross itself.");
        }

        return AreaKm2(polygon) > MaxBoundaryAreaKm2
            ? Error.Validation("organization.boundary_too_large", $"A boundary covers at most {MaxBoundaryAreaKm2} km²; check the coordinates.")
            : polygon;
    }

    /// <summary>The one ring of 4 to <see cref="MaxBoundaryPoints"/> points in range; null otherwise.</summary>
    private static IReadOnlyList<IReadOnlyList<double>>? SingleRing(IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>> rings)
    {
        if (rings.Count != 1 || rings[0] is not { Count: >= 4 and <= MaxBoundaryPoints } ring)
        {
            return null;
        }

        return ring.All(IsPoint) ? ring : null;
    }

    /// <summary>Valid, its ring simple (no self-intersection), and with an area.</summary>
    private static bool IsSimpleArea(Polygon polygon)
    {
        if (!polygon.IsValid || !polygon.Shell.IsSimple)
        {
            return false;
        }

        return polygon.Area != 0;
    }

    /// <summary>A [longitude, latitude] point in range.</summary>
    private static bool IsPoint(IReadOnlyList<double> point) => point is { Count: 2 } && IsWithin(point[0], 180) && IsWithin(point[1], 90);

    /// <summary>A finite number from −<paramref name="limit"/> to <paramref name="limit"/>.</summary>
    private static bool IsWithin(double value, double limit) => double.IsFinite(value) && value >= -limit && value <= limit;

    /// <summary>An optional text fits when it is absent or reads within <paramref name="max"/> characters.</summary>
    private static bool Fits(string? value, int max) => value is null || Text(value, max) is not null;

    /// <summary>Approximate area on the sphere (equirectangular projection at the polygon's latitude): enough for a sanity limit.</summary>
    public static double AreaKm2(Polygon polygon)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        const double KmPerDegree = 111.32;
        var latitude = polygon.Centroid.Y * Math.PI / 180;
        return polygon.Area * KmPerDegree * KmPerDegree * Math.Cos(latitude);
    }

    private static string? Text(string? value, int max)
    {
        var text = string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > max || text.Any(char.IsControl) ? null : text;
    }

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : Text(value, AddressMaxLength);

    [GeneratedRegex("^[A-Z0-9](?:[A-Z0-9-]{0,18}[A-Z0-9])$")]
    private static partial Regex CodePattern();
}
