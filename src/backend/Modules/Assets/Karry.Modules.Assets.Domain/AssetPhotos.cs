using System.Security.Cryptography;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Assets.Domain;

/// <summary>An asset photo as stored: fingerprint (it names the object), media type and size.</summary>
public sealed record AssetPhoto(string Sha256, string ContentType, int Bytes);

/// <summary>Asset photos (US-P1-AST-02 AC1): JPEG, PNG or WebP up to 5 MB, the type read from the content, never from the request.</summary>
public static class AssetPhotos
{
    public const int MaxBytes = 5 * 1024 * 1024;

    public static readonly Error TypeUnsupported = Error.Validation("assets.photo_type_unsupported", "A photo is a JPEG, PNG or WebP image.");

    public static readonly Error TooLarge = Error.Validation("assets.photo_too_large", "A photo is at most 5 MB.").With("maxBytes", MaxBytes);

    public static readonly Error NotFound = Error.NotFound("assets.photo_not_found", "This asset has no photo.");

    public static readonly Error Unavailable = Error.BusinessRule("assets.photos_unavailable", "Photo storage is not configured on this server.");

    /// <summary>The object key under the company's prefix: the fingerprint changes with the photo, so a new photo never overwrites the old one.</summary>
    public static string Key(AssetId asset, AssetPhoto photo) => $"{asset}/photo-{photo.Sha256}";

    public static Result<AssetPhoto> Create(ReadOnlySpan<byte> content)
    {
        if (content.Length > MaxBytes)
        {
            return TooLarge;
        }

        if (Sniff(content) is not { } type)
        {
            return TypeUnsupported;
        }

        return new AssetPhoto(Convert.ToHexStringLower(SHA256.HashData(content)), type, content.Length);
    }

    public static string? Sniff(ReadOnlySpan<byte> content) => content switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };
}
