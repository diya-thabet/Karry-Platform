using Karry.SharedKernel.Flags;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Flags.Domain;

/// <summary>Where a flag value came from, most specific first.</summary>
public enum FlagSource
{
    User,
    Tenant,
    Platform,
    Environment,
    Default,
}

/// <summary>The values set for a flag at each level, from the widest to the most specific; null where none is set.</summary>
public sealed record FlagLevels(bool? Environment, bool? Platform, bool? Tenant, bool? User);

/// <summary>
/// Evaluation (US-P1-PLT-05 AC1): the user's override, else the company's, else the platform-wide value, else the
/// environment's configured value, else the declared default.
/// </summary>
public static class FlagRules
{
    public static (bool Value, FlagSource Source) Evaluate(FlagDefinition flag, FlagLevels levels)
    {
        ArgumentNullException.ThrowIfNull(flag);
        ArgumentNullException.ThrowIfNull(levels);
        return levels.User is { } u ? (u, FlagSource.User)
            : levels.Tenant is { } t ? (t, FlagSource.Tenant)
            : levels.Platform is { } p ? (p, FlagSource.Platform)
            : levels.Environment is { } e ? (e, FlagSource.Environment)
            : (flag.Default, FlagSource.Default);
    }

    public static Error? Validate(string? key, string? subject)
    {
        if (FeatureFlags.Find(key) is null)
        {
            return Error.Validation("flags.flag_unknown", $"Unknown flag '{key}': flags are declared in Karry.SharedKernel.Flags.FeatureFlags.");
        }

        var trimmed = subject?.Trim() ?? string.Empty;
        return trimmed.Length > TenantFlag.SubjectMaxLength || trimmed.Any(char.IsControl)
            ? Error.Validation("flags.subject_invalid", $"A user subject is at most {TenantFlag.SubjectMaxLength} characters.")
            : null;
    }
}
