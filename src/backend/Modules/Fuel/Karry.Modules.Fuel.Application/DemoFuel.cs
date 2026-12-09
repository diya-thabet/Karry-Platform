using Karry.Modules.Fuel.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// A demo company's diesel tank (P3.9 slice 9b), for local and demo environments only (the host refuses <c>seed-demo</c>
/// in production): one tank on a site with its calibration table, so the tablet has something to dip and the browser tests
/// have a storage to read back. Goes through the same operations as the API, as a Tenant Admin (<c>DemoCaller</c>).
/// Idempotent: a company that already has a storage is left as it is.
/// </summary>
public sealed class DemoFuelSeeder(StorageOperations storages, CalibrationOperations calibrations, ISiteDirectory sites)
{
    /// <summary>A straight table: 0 to 200 cm for 0 to 20 000 L (100 L a centimetre), so a dip is easy to check by eye.</summary>
    public const string Table = "0;0\n100;10000\n200;20000";

    public async Task<int> SeedAsync(string siteCode, CancellationToken cancellationToken)
    {
        if ((await storages.ListAsync(null, true, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return 0;
        }

        var site = (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Code == siteCode)
            ?? throw new InvalidOperationException($"Demo tank: no site {siteCode}");
        var input = new StorageInput { SiteId = site.Id, Code = "CUV-01", Kind = "tank", Product = "diesel", Name = "Cuve gasoil", CapacityLitres = 20_000m };
        var registered = Done(await storages.RegisterAsync(input, cancellationToken).ConfigureAwait(false), "tank");
        Done(await calibrations.AddAsync(registered.Id, new CalibrationInput { Csv = Table }, cancellationToken).ConfigureAwait(false), "table");
        return 1;
    }

    private static T Done<T>(Result<T> result, string what) =>
        result.IsSuccess ? result.Value : throw new InvalidOperationException($"Demo {what}: {result.Error.Code}");
}
