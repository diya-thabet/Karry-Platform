using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Trust.Domain;
using Karry.Modules.Trust.Infrastructure;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Trust.Tests.TrustSql;

namespace Karry.Modules.Trust.Tests;

/// <summary>
/// Envelopes stored with a tablet's command (ADR-0033 §4) on real PostgreSQL with the real roles and migration:
/// checked, append-only, with their ledger entry in the same transaction.
/// </summary>
[Trait("Story", "US-P2-SIG-02")]
public sealed class EnvelopeRecorderTests(LedgerDatabase postgres) : IClassFixture<LedgerDatabase>, IAsyncLifetime
{
    private static readonly Guid TenantA = Guid.Parse("01970000-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("01970000-0000-7000-8000-00000000000b");
    private static readonly DateTimeOffset ReceivedAt = new(2026, 11, 9, 6, 3, 0, TimeSpan.Zero);
    private static readonly JsonElement Vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "signature-envelope.json"))).RootElement;

    private readonly EnrolledTablets devices = new();
    private KarryDatabase database = null!;
    private ServiceProvider services = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Minimal => Vectors.GetProperty("valid")[0];

    private static Guid VectorDevice => Guid.Parse(Minimal.GetProperty("envelope").GetProperty("signer").GetProperty("deviceId").GetString()!);

    public async ValueTask InitializeAsync()
    {
        database = await postgres.Server.NewKarryDatabaseAsync();
        await using (var migrations = new ServiceCollection().AddLogging().AddTrustInfrastructure(database.App).BuildServiceProvider())
        {
            await MigrationRunner.MigrateAsync(migrations, database.Owner, CancellationToken.None);
        }

        services = new ServiceCollection().AddLogging().AddTrustInfrastructure(database.App).AddSingleton<IDeviceDirectory>(devices).BuildServiceProvider();
        var key = Vectors.GetProperty("devicePublicKey");
        devices.Keys[VectorDevice] = (Base64Url.DecodeFromChars(key.GetProperty("x").GetString()), Base64Url.DecodeFromChars(key.GetProperty("y").GetString()));
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
    }

    [Fact]
    public async Task A_valid_envelope_is_stored_as_signed_with_its_ledger_entry_and_a_second_copy_adds_nothing()
    {
        var submission = Submission(Minimal);

        var first = await RecordAsync(submission);
        var again = await RecordAsync(submission with { CommandId = Guid.CreateVersion7() });

        var hash = Minimal.GetProperty("envelopeHash").GetString()!;
        first.Should().Be(new EnvelopeOutcome.Recorded(hash));
        again.Should().Be(new EnvelopeOutcome.AlreadyRecorded(hash));
        (await ScalarAsync<string>(database.Admin, "SELECT canonical FROM audit.signature_envelopes")).Should().Be(Minimal.GetProperty("canonical").GetString());
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.signature_envelopes")).Should().Be(1);
        var ledger = await ScalarAsync<string>(database.Admin, $"SELECT payload::text FROM audit.ledger_entries WHERE event_type = '{EnvelopeLedger.ReceivedEvent}'");
        JsonNode.Parse(ledger)!["envelopeHash"]!.GetValue<string>().Should().Be(hash);
        // A typed event: the audit viewer turns it back into the event and finds the envelope to verify.
        (new EventSerializer([typeof(EnvelopeReceived).Assembly]).Deserialize(EnvelopeLedger.ReceivedEvent, ledger) as EnvelopeReceived)!.EnvelopeHash.Should().Be(hash);
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.ledger_entries")).Should().Be(1);
    }

    [Fact]
    [Trait("Story", "US-P2-SIG-05")]
    public async Task The_handwritten_signature_image_of_an_envelope_is_its_signed_image_hash_and_none_without_one()
    {
        var full = Vectors.GetProperty("valid")[1];
        await RecordAsync(Submission(Minimal));
        await RecordAsync(Submission(full));
        var (minimalId, fullId) = (Guid.Parse(Minimal.GetProperty("envelope").GetProperty("envelopeId").GetString()!), Guid.Parse(full.GetProperty("envelope").GetProperty("envelopeId").GetString()!));

        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(TenantA));
        var images = await scope.ServiceProvider.GetRequiredService<IEnvelopeImages>().ImageHashesAsync([minimalId, fullId, Guid.CreateVersion7()], Ct);

        images.Should().BeEquivalentTo(new Dictionary<Guid, string>
        {
            [fullId] = full.GetProperty("envelope").GetProperty("handwritten").GetProperty("imageHash").GetString()!,
        }, "the minimal envelope has no handwritten signature and an unknown one is left out");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-SIG-002")]
    public async Task An_envelope_changed_after_signing_is_refused_and_nothing_is_written()
    {
        using var changed = JsonDocument.Parse(Minimal.GetProperty("tamperedCanonical").GetString()!);

        var outcome = await RecordAsync(Submission(VectorDevice, Signed(Minimal) with { Envelope = changed.RootElement }));

        outcome.Should().Be(new EnvelopeOutcome.Refused(EnvelopeCodes.SignatureInvalid));
        (await ScalarAsync<long>(database.Admin, "SELECT (SELECT count(*) FROM audit.signature_envelopes) + (SELECT count(*) FROM audit.ledger_entries)")).Should().Be(0);
    }

    [Fact]
    public async Task An_envelope_naming_another_tablet_a_malformed_one_and_an_unknown_tablet_are_refused()
    {
        var signed = Signed(Minimal);
        using var malformed = JsonDocument.Parse(Vectors.GetProperty("invalid")[0].GetProperty("envelope").GetRawText());
        var unknownDevice = Guid.CreateVersion7();
        var otherTablet = Signed(Guid.CreateVersion7(), unknownDevice, 1);

        (await RecordAsync(Submission(Guid.CreateVersion7(), signed))).Should().Be(new EnvelopeOutcome.Refused(EnvelopeCodes.DeviceMismatch));
        (await RecordAsync(Submission(VectorDevice, signed with { Envelope = malformed.RootElement }))).Should().Be(new EnvelopeOutcome.Refused(EnvelopeCodes.Invalid));
        devices.Keys.Remove(unknownDevice);
        (await RecordAsync(Submission(unknownDevice, otherTablet))).Should().Be(new EnvelopeOutcome.Refused(EnvelopeCodes.SignatureInvalid));
    }

    [Fact]
    [Trait("TestCase", "TC-P2-SIG-003")]
    public async Task A_revoked_tablets_envelope_is_refused_even_with_a_valid_signature_and_nothing_is_written()
    {
        devices.Revoked.Add(VectorDevice);

        var outcome = await RecordAsync(Submission(Minimal));

        outcome.Should().Be(new EnvelopeOutcome.Refused(EnvelopeCodes.DeviceRevoked));
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.signature_envelopes")).Should().Be(0);
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.ledger_entries")).Should().Be(0);
    }

    [Fact]
    public async Task The_same_envelope_ID_with_other_content_is_refused()
    {
        var (id, device) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var first = Signed(id, device, 1);
        var second = Signed(id, device, 2);

        (await RecordAsync(Submission(device, first))).Should().BeOfType<EnvelopeOutcome.Recorded>();
        (await RecordAsync(Submission(device, second))).Should().Be(new EnvelopeOutcome.Refused(EnvelopeCodes.Conflict));
    }

    [Fact]
    [Trait("TestCase", "TC-P2-SIG-007")]
    public async Task The_application_role_can_neither_change_nor_delete_an_envelope_and_another_company_does_not_see_it()
    {
        await RecordAsync(Submission(Minimal));

        foreach (var sql in new[] { "UPDATE audit.signature_envelopes SET record_version = 2", "DELETE FROM audit.signature_envelopes", "TRUNCATE audit.signature_envelopes" })
        {
            await FluentActions.Awaiting(() => AsTenantAsync(sql)).Should().ThrowAsync<PostgresException>(sql);
        }

        // The owner sees the row only under its tenant (RLS is forced), and then the trigger refuses the change.
        await FluentActions.Awaiting(() => ExecuteAsync(database.Owner, $"SELECT set_config('app.tenant_id', '{TenantA}', false); UPDATE audit.signature_envelopes SET record_version = 2"))
            .Should().ThrowAsync<PostgresException>("the trigger refuses even the owner").Where(e => e.MessageText.Contains("append-only", StringComparison.Ordinal));
        (await EnvelopesSeenByAsync(TenantB)).Should().Be(0);
        (await EnvelopesSeenByAsync(TenantA)).Should().Be(1);
    }

    private static EnvelopeSubmission Submission(Guid device, SignedEnvelope signed) =>
        new(TenantA, device, Guid.CreateVersion7(), signed.Envelope, signed.Signature, ReceivedAt);

    /// <summary>A vector as its tablet sent it.</summary>
    private static EnvelopeSubmission Submission(JsonElement vector) => Submission(VectorDevice, Signed(vector));

    private static SignedEnvelope Signed(JsonElement vector) => new(vector.GetProperty("envelope"), vector.GetProperty("deviceSignature").GetString()!);

    /// <summary>The minimal vector's envelope with another ID, tablet and version, signed by <paramref name="device"/>'s own key.</summary>
    private SignedEnvelope Signed(Guid envelopeId, Guid device, int recordVersion)
    {
        var node = JsonNode.Parse(Minimal.GetProperty("envelope").GetRawText())!;
        node["envelopeId"] = envelopeId.ToString();
        node["recordVersion"] = recordVersion;
        node["signer"]!["deviceId"] = device.ToString();
        return devices.Sign(device, JsonSerializer.SerializeToElement(node));
    }

    private async Task<EnvelopeOutcome> RecordAsync(EnvelopeSubmission submission)
    {
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var scope = services.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<IEnvelopeRecorder>().RecordAsync(connection, transaction, submission, Ct);
        await transaction.CommitAsync(Ct);
        return outcome;
    }

    private Task AsTenantAsync(string sql) => TrustSql.AsTenantAsync(database.App, TenantA, async transaction =>
    {
        await using var command = new NpgsqlCommand(sql, transaction.Connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
    });

    private async Task<long> EnvelopesSeenByAsync(Guid tenant)
    {
        var seen = -1L;
        await TrustSql.AsTenantAsync(database.App, tenant, async transaction =>
        {
            await using var command = new NpgsqlCommand("SELECT count(*) FROM audit.signature_envelopes", transaction.Connection, transaction);
            seen = (long)(await command.ExecuteScalarAsync(Ct))!;
        });
        return seen;
    }
}
