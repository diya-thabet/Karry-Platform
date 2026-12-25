using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Assets.Application;

/// <summary>The photos of meter events (ADR-0036 §5), kept under the company's prefix by their fingerprint.</summary>
internal sealed class MeterEventPhotos(IObjectStore files, ITenantContext tenant)
{
    /// <summary>An event names a photo that was not uploaded for this meter.</summary>
    public static readonly Error PhotoMissing = Error.Validation("assets.meter_event_photo_missing", "Upload each photo of the event first.");

    /// <summary>
    /// The event's photos must have been uploaded first; none can be checked without storage. Ill-formed references are
    /// the event's own error (<see cref="MeterRules.EventPhotos"/>), reported when it is recorded.
    /// </summary>
    public async Task<Error?> ProblemAsync(MeterId meterId, IReadOnlyList<string>? photos, CancellationToken cancellationToken)
    {
        if (photos is null || MeterRules.EventPhotos(photos) is not null)
        {
            return null;
        }

        if (!files.Available)
        {
            return AssetPhotos.Unavailable;
        }

        foreach (var photo in photos)
        {
            if (await files.GetAsync(Key(meterId, photo), cancellationToken).ConfigureAwait(false) is null)
            {
                return PhotoMissing.With("photo", photo);
            }
        }

        return null;
    }

    /// <summary>Keeps the photo (the same one twice is one object) and returns its <c>sha256:</c> reference.</summary>
    public async Task<Result<string>> KeepAsync(MeterId meterId, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        if (!files.Available)
        {
            return AssetPhotos.Unavailable;
        }

        var photo = AssetPhotos.Create(content.Span);
        if (!photo.IsSuccess)
        {
            return photo.Error;
        }

        var reference = "sha256:" + photo.Value.Sha256;
        await files.PutAsync(Key(meterId, reference), content.ToArray(), photo.Value.ContentType, cancellationToken).ConfigureAwait(false);
        return reference;
    }

    /// <summary>The reference could name a photo here: it is well formed and there is storage.</summary>
    public bool CanHold(string reference) => MeterRules.IsPhotoReference(reference) && files.Available;

    public Task<StoredObject?> FindAsync(MeterId meterId, string reference, CancellationToken cancellationToken) =>
        files.GetAsync(Key(meterId, reference), cancellationToken);

    private string Key(MeterId meterId, string reference) =>
        ObjectKeys.ForTenant(Tenant.Value, "assets", $"meters/{meterId}/evidence-{reference["sha256:".Length..]}");

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Assets need a tenant.");
}
