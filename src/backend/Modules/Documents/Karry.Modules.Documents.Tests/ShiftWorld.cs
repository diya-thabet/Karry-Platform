using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Documents.Tests;

/// <summary>The other modules as their contracts answer, for one company with one site.</summary>
internal sealed class ShiftWorld : ITenantDirectory, ISiteDirectory, IShiftEntriesOfShift, IReviewOutcomes, IUserNames, IAssetDirectory, IEnvelopeImages
{
    public static readonly TenantId Company = new(Guid.Parse("0192f0a1-0000-7000-8000-0000000000a1"));
    public static readonly SiteSummary Site = new(Guid.Parse("0192f0a1-0000-7000-8000-000000000051"), "CAR-KAK", "Carrière de Kakoulima", "Africa/Conakry", false);
    public static readonly Guid Excavator = Guid.Parse("0192f0a1-0000-7000-8000-0000000000e1");
    public static readonly Guid Operator = Guid.Parse("0192f0a1-0000-7000-8000-0000000000f1");
    public static readonly Guid Tablet = Guid.Parse("0192f0a1-0000-7000-8000-0000000000d7");

    public List<ShiftReportEntry> Entries { get; } = [];

    public List<ReviewOutcome> Outcomes { get; } = [];

    public Dictionary<Guid, string> Images { get; } = [];

    public Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantId>>([Company]);

    public Task<TenantSummary?> FindAsync(TenantId tenant, CancellationToken cancellationToken) =>
        Task.FromResult<TenantSummary?>(tenant == Company ? new TenantSummary(Company, "demo-carriere-b", "Carrière Démo B") : null);

    public Task<SiteSummary?> FindAsync(Guid siteId, CancellationToken cancellationToken) => Task.FromResult(siteId == Site.Id ? Site : null);

    Task<IReadOnlyList<SiteSummary>> ISiteDirectory.ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SiteSummary>>([Site]);

    public Task<IReadOnlyList<ShiftReportEntry>> OfShiftAsync(Guid siteId, DateOnly shiftDate, string shiftCode, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ShiftReportEntry>>(siteId == Site.Id ? Entries : []);

    public Task<IReadOnlyList<ReviewOutcome>> OfRecordsAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ReviewOutcome>>([.. Outcomes.Where(o => recordIds.Contains(o.RecordId))]);

    public Task<IReadOnlyDictionary<string, string>> BySubjectAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(subjects.Contains("ctl-1") ? new Dictionary<string, string> { ["ctl-1"] = "Awa Camara" } : []);

    public Task<IReadOnlyDictionary<Guid, string>> ByIdAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(userIds.Contains(Operator) ? new Dictionary<Guid, string> { [Operator] = "Mamadou Diallo" } : []);

    Task<AssetSummary?> IAssetDirectory.FindAsync(Guid assetId, CancellationToken cancellationToken) =>
        Task.FromResult<AssetSummary?>(assetId == Excavator ? new AssetSummary(Excavator, "PEL-01", "excavator") { Sites = [] } : null);

    public Task<IReadOnlyDictionary<Guid, string>> ImageHashesAsync(IReadOnlyCollection<Guid> envelopeIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(Images.Where(i => envelopeIds.Contains(i.Key)).ToDictionary());
}
