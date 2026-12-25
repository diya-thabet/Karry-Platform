using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>The signed records: a checklist, and the start of a segment.</summary>
public sealed partial class ChecklistSubmissionHandlersTests
{
    /// <summary>A checklist as it is signed: answers to a version, for the excavator, by the operator, that morning unless said otherwise.</summary>
    private sealed record SignedChecklist(ChecklistTemplate Template, JsonArray Answers)
    {
        public Guid Root { get; init; } = Guid.CreateVersion7();

        public DateTimeOffset SubmittedAt { get; init; } = Morning;

        /// <summary>The version number it names: the template's own unless given.</summary>
        public int TemplateVersion { get; init; } = Template.Version;

        public Guid Asset { get; init; } = ChecklistSubmissionHandlersTests.Asset;

        public string RecordType { get; init; } = ChecklistRules.RecordType;

        public Guid Signer { get; init; } = Operator;
    }

    private static JsonArray Answers(params (string Item, string Answer, string? Photo)[] answers) =>
        [.. answers.Select(a => (JsonNode)(a.Photo is null
            ? new JsonObject { ["item"] = a.Item, ["answer"] = a.Answer }
            : new JsonObject { ["item"] = a.Item, ["answer"] = a.Answer, ["photo"] = a.Photo }))];

    private JsonObject Submit(SignedChecklist checklist) => Signed(
        new JsonObject
        {
            ["rootId"] = checklist.Root.ToString(),
            ["version"] = 1,
            ["templateId"] = checklist.Template.Id.Value.ToString(),
            ["templateVersion"] = checklist.TemplateVersion,
            ["assetId"] = checklist.Asset.ToString(),
            ["submittedAt"] = checklist.SubmittedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
            ["answers"] = checklist.Answers,
        },
        checklist.RecordType,
        checklist.Signer);

    private JsonObject Start(DateTimeOffset startedAt, Guid signer) => Signed(new JsonObject
    {
        ["rootId"] = Guid.CreateVersion7().ToString(),
        ["version"] = 1,
        ["assetId"] = Asset.ToString(),
        ["meterId"] = HourMeter.ToString(),
        ["startedAt"] = startedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
        ["startValue"] = "100.0",
        ["fuelStartPercent"] = 80,
        ["startPhoto"] = Photo,
    }, ShiftEntryRules.RecordType, signer);

    private JsonObject Signed(JsonObject record, string recordType, Guid signer)
    {
        using var recordDocument = JsonDocument.Parse(record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = recordType,
            ["recordId"] = record["rootId"]!.GetValue<string>(),
            ["recordVersion"] = 1,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(recordDocument.RootElement),
            ["signer"] = new JsonObject { ["userId"] = signer.ToString(), ["role"] = "operator", ["deviceId"] = Device.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = "2026-11-09T06:02:11.250+00:00", ["appVersion"] = "1.5.0" },
        };
        return new JsonObject { ["record"] = record, ["envelope"] = envelope, ["deviceSignature"] = devices.Sign(envelope) };
    }
}
