using System.Text.Json;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Inventory.Application;

/// <summary>What an envelope says of itself, read before Trust has judged it: what is not an ID reads as empty, and Trust then refuses the envelope.</summary>
internal static class SignedFacts
{
    private const int PackMaxLength = 100;

    public static Guid EnvelopeId(this SignedPayload payload) => IdIn(payload.Envelope, "envelopeId");

    public static Guid SignerId(this SignedPayload payload) => payload.Envelope.TryGetProperty("signer", out var signer) ? IdIn(signer, "userId") : Guid.Empty;

    public static string? RecordHash(this SignedPayload payload) =>
        payload.Envelope.TryGetProperty("payloadHash", out var hash) && hash.ValueKind == JsonValueKind.String ? hash.GetString() : null;

    /// <summary>1 to 100 lines, each of an item and a quantity, with texts that can be kept.</summary>
    public static bool AreLines(IReadOnlyList<IssueLineInput> lines) => lines.Count is > 0 and <= StockIssuing.MaxLines && lines.All(IsLine);

    public static bool Fits(string? text, int longest) => text is null || text.Length <= longest;

    private static bool IsLine(IssueLineInput? line) =>
        line is not null && StockRules.IsQuantity(line.Quantity) && line.ItemId != Guid.Empty && Fits(line.Pack, PackMaxLength) && Fits(line.Lot, Batch.MaxLength) && HasSerials(line.Serials);

    private static bool HasSerials(IReadOnlyList<string>? serials) => serials is null || serials.All(serial => serial is not null && Fits(serial, Batch.MaxLength));

    private static Guid IdIn(JsonElement json, string member) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(member, out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;
}
