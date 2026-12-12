using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Application;
using Karry.Modules.Sync.Application;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Tenancy;

namespace Karry.Host.Demo;

/// <summary>One record to hand to a tablet to sign: what it is, who signs it, when, and the photos it names.</summary>
internal sealed record DemoRecord(JsonObject Record, string Type, string IdMember, DemoSigner Signer)
{
    /// <summary>When the record was made, as its tablet's clock says.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>Who received the fuel and signs it a second time (ADR-0052), for a refuel.</summary>
    public DemoSigner? Receiver { get; init; }

    /// <summary>The record's version: 2 for the end of a shift, which continues its start.</summary>
    public int Version { get; init; } = 1;

    /// <summary>The photos the record names (<c>sha256:</c> references); each is a made-up blob.</summary>
    public IReadOnlyList<string> Photos { get; init; } = [];
}

/// <summary>A person of the field crew who signs: their user ID and role.</summary>
internal sealed record DemoSigner(Guid UserId, string Role);

/// <summary>The company and site a tablet is enrolled on: the tenant, its slug and the site.</summary>
internal sealed record DemoPlace(TenantId Tenant, string Slug, Guid Site);

/// <summary>
/// A field tablet of a generated demo company, as the field app is (ADR-0028, ADR-0033): enrolled through the real
/// enrollment with its own P-256 key, it signs each record's envelope and each command, and uploads through the same
/// <see cref="SyncUploads"/> a real tablet reaches over HTTP, so every check, flag and ledger entry applies (ADR-0054).
/// </summary>
internal sealed class DemoTablet : IDisposable
{
    private const int PhotoBytes = 180_000;

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TenantId tenant;
    private readonly DemoEvidence evidence;
    private long sequence;

    private DemoTablet(TenantId tenant, Guid site, DemoEvidence evidence)
    {
        (this.tenant, Site, this.evidence) = (tenant, site, evidence);
    }

    public Guid DeviceId { get; private set; }

    public Guid Site { get; }

    /// <summary>Enrols a new tablet on the site, as a Tenant Admin's enrollment code and the tablet's proof of its key.</summary>
    public static async Task<DemoTablet> EnrollAsync(IServiceProvider services, DemoPlace place, CancellationToken cancellationToken)
    {
        var (tenant, slug, site) = (place.Tenant, place.Slug, place.Site);
        var tablet = new DemoTablet(tenant, site, services.GetRequiredService<DemoEvidence>());
        await using var admin = services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(admin.ServiceProvider, tenant);
        var code = (await admin.ServiceProvider.GetRequiredService<DeviceAdministration>().CreateEnrollmentAsync(new CreateEnrollment(site), cancellationToken).ConfigureAwait(false)).Value.Code;
        var point = tablet.key.ExportParameters(false).Q;
        var proof = tablet.key.SignData(Encoding.UTF8.GetBytes($"karry-enroll:{code}"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        await using var enrolment = services.CreateAsyncScope();
        var enrolled = await enrolment.ServiceProvider.GetRequiredService<EnrollDeviceHandler>().HandleAsync(
            new EnrollDevice(
                slug, code, new DevicePublicKey("EC", "P-256", Base64Url.EncodeToString(point.X), Base64Url.EncodeToString(point.Y)),
                Base64Url.EncodeToString(proof), "Tablette démo", "Galaxy Tab A9", "Android 14", "1.0.0"), cancellationToken).ConfigureAwait(false);
        tablet.DeviceId = enrolled.IsSuccess ? enrolled.Value.DeviceId : throw new InvalidOperationException($"Demo tablet: {enrolled.Error.Code}");
        return tablet;
    }

    /// <summary>The record signed in the envelope v1 by its signer, with its photos' captures and evidence, as a command's payload.</summary>
    public JsonObject Sign(DemoRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var envelope = Envelope(record, record.Signer);
        var payload = new JsonObject
        {
            ["record"] = record.Record.DeepClone(),
            ["envelope"] = envelope,
            ["deviceSignature"] = SignEnvelope(envelope),
            ["captures"] = new JsonArray([.. record.Photos.Select(photo => (JsonNode)new JsonObject { ["sha256"] = Hex(photo) })]),
            ["evidence"] = new JsonArray([.. record.Photos.Select(photo => (JsonNode)Evidence(photo))]),
        };
        if (record.Receiver is { } receiver)
        {
            var second = Envelope(record, receiver);
            payload["coSignature"] = new JsonObject { ["envelope"] = second, ["deviceSignature"] = SignEnvelope(second) };
        }

        return payload;
    }

    /// <summary>A command at <paramref name="at"/>, signed over its canonical form, next in the tablet's sequence.</summary>
    public UploadedCommand Command(string type, JsonObject payload, DateTimeOffset at)
    {
        var unsigned = new UploadedCommand(Guid.CreateVersion7(at).ToString("D"), ++sequence, type, JsonSerializer.SerializeToElement(payload), Time(at), null);
        var body = CommandBody.Canonical(unsigned) ?? throw new InvalidOperationException($"Demo command {type} has no canonical form.");
        return unsigned with { Signature = Base64Url.EncodeToString(key.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) };
    }

    /// <summary>Uploads the commands as one batch; the receipt says what became of each.</summary>
    public async Task<BatchReceipt> UploadAsync(IServiceProvider services, IReadOnlyList<UploadedCommand> commands, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var uploaded = await scope.ServiceProvider.GetRequiredService<SyncUploads>()
            .UploadAsync(new DeviceCaller(DeviceId, Site, Revoked: false, at), new UploadBatch(commands), cancellationToken).ConfigureAwait(false);
        return uploaded.IsSuccess ? uploaded.Value : throw new InvalidOperationException($"Demo upload: {uploaded.Error.Code}");
    }

    /// <summary>A made-up photo by its seed: the reference a record names, which the stand-in store will vouch for.</summary>
    public string Photo(string seed)
    {
        var hex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed)));
        evidence.Pretend(EvidenceKeys.For(tenant.Value, DeviceId, hex), new BlobHead(PhotoBytes, SyncBlobRules.ToBase64(hex), "image/jpeg"));
        return $"sha256:{hex}";
    }

    public void Dispose() => key.Dispose();

    private JsonObject Envelope(DemoRecord record, DemoSigner signer)
    {
        using var document = JsonDocument.Parse(record.Record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7(record.At).ToString("D"),
            ["recordType"] = record.Type,
            ["recordId"] = record.Record[record.IdMember]!.GetValue<string>(),
            ["recordVersion"] = record.Version,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(document.RootElement),
            ["signer"] = new JsonObject { ["userId"] = signer.UserId.ToString("D"), ["role"] = signer.Role, ["deviceId"] = DeviceId.ToString("D") },
            ["context"] = new JsonObject { ["deviceTime"] = Time(record.At), ["appVersion"] = "1.0.0" },
        };
        if (record.Photos.Count > 0)
        {
            envelope["evidence"] = new JsonArray([.. record.Photos.Distinct(StringComparer.Ordinal).Select(photo => (JsonNode)JsonValue.Create(photo)!)]);
        }

        return envelope;
    }

    private static JsonObject Evidence(string photo) => new() { ["sha256"] = Hex(photo), ["size"] = PhotoBytes, ["contentType"] = "image/jpeg" };

    private static string Hex(string photo) => photo["sha256:".Length..];

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private string SignEnvelope(JsonObject envelope) => Base64Url.EncodeToString(
        key.SignData(Karry.SharedKernel.Canonical.JsonCanonicalizer.Canonicalize(envelope.ToJsonString()), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}
