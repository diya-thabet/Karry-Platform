using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Application;

/// <summary>A new custom role, from scratch or cloned from <see cref="BasedOn"/> (whose content fills what is left out).</summary>
public sealed record CreateRole(
    string? Name, string? Description, string? BasedOn, bool? Office, IReadOnlyList<string>? Permissions, IReadOnlyDictionary<string, string>? FieldLevels);

/// <summary>Replaces a custom role's name, description, permissions and field levels (a field left out gets its fallback).</summary>
public sealed record ChangeRole(string? Name, string? Description, IReadOnlyList<string>? Permissions, IReadOnlyDictionary<string, string>? FieldLevels);

/// <summary>Replaces a role's field levels (a field left out gets the catalogue default of a default role, its fallback otherwise).</summary>
public sealed record ChangeFieldLevels(IReadOnlyDictionary<string, string>? FieldLevels);

/// <summary>
/// Custom roles and field levels (US-P1-IAM-05, US-P1-IAM-07 AC1). The endpoints require <c>identity.roles.manage</c>;
/// here, the rules:
/// <list type="bullet">
/// <item>default roles keep the permissions the modules declare (clone them to change them); their field levels are company policy;</item>
/// <item>only permissions and fields the modules declare; no privileged permission the caller lacks tenant-wide (threat T-13);</item>
/// <item>a privileged change (a privileged permission added or removed, a field raised to read or write, a privileged
/// role deleted) needs a sign-in of the last 5 minutes (AC3);</item>
/// <item>a role someone holds cannot be deleted; every change is in the ledger with before and after (AC2).</item>
/// </list>
/// </summary>
public sealed class RoleAdministration(
    IRoleStore store, RoleDirectory directory, ICallerAccess caller, ITenantContext tenant, IAccessCache cache, MfaSync mfa, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("identity.role_not_found", "No such role in this company.");

    public async Task<Result<RoleView>> CreateAsync(CreateRole command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var found = BasisOf(roles, command.BasedOn);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var basis = found.Value;
        var permissions = PermissionsOf(command, basis);
        var levels = ValidLevels(command.FieldLevels, basis?.FieldLevels, permissions);
        if (!levels.IsSuccess)
        {
            return levels.Error;
        }

        if (Refusal(permissions, Empty, Effective(permissions, levels.Value)) is { } refused)
        {
            return refused;
        }

        var created = CustomRole.Create(clock, Tenant, new NewRole(
            new RoleDraft(command.Name, command.Description, permissions, levels.Value), basis?.Code, OfficeOf(command, basis), caller.Subject));
        if (!created.IsSuccess)
        {
            return created.Error;
        }

        store.Add(created.Value);
        return await SavedAsync(created.Value.Code, roles, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<RoleView>> ChangeAsync(string code, ChangeRole command, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var loaded = await CurrentAsync(code, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!loaded.IsSuccess)
        {
            return loaded.Error;
        }

        var (roles, current) = loaded.Value;

        if (current.IsDefault)
        {
            return Error.BusinessRule("identity.default_role_readonly", "A default role's permissions cannot change; copy it to make your own.");
        }

        var permissions = command.Permissions ?? [];
        var levels = ValidLevels(command.FieldLevels, null, permissions);
        if (!levels.IsSuccess)
        {
            return levels.Error;
        }

        // Only permissions it gains count for escalation: anyone allowed to manage roles may remove rights.
        var added = permissions.Where(p => !current.Permissions.Contains(p)).ToList();
        if (Refusal(added, current, Effective(permissions, levels.Value)) is { } refused)
        {
            return refused;
        }

        var draft = new RoleDraft(command.Name, command.Description, permissions, levels.Value);
        var changed = await ApplyAsync(code, draft, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        return changed.Value ? await SavedAsync(code, roles, cancellationToken).ConfigureAwait(false) : current;
    }

    private async Task<Result<bool>> ApplyAsync(string code, RoleDraft draft, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var stored = await StoredAsync(code, expectedVersion, cancellationToken).ConfigureAwait(false);
        return stored.IsSuccess ? stored.Value.Change(clock, draft, caller.Subject) : stored.Error;
    }

    /// <summary>The permissions asked for, else the basis role's, else none.</summary>
    private static IReadOnlyCollection<string> PermissionsOf(CreateRole command, RoleView? basis) =>
        command.Permissions ?? (IReadOnlyCollection<string>?)basis?.Permissions ?? [];

    /// <summary>An office role unless said otherwise, by the request or the basis role.</summary>
    private static bool OfficeOf(CreateRole command, RoleView? basis) => command.Office ?? basis?.Office ?? true;

    /// <summary>Granting what the caller does not hold refuses first; then a privileged change asks for a recent sign-in.</summary>
    private Error? Refusal(IEnumerable<string> gained, RoleView before, RoleView after) => Escalation(gained) ?? StepUpFor(before, after);

    /// <summary>
    /// The stored custom role. The role list may be cached: the stored row decides. A change that alters nothing never
    /// reaches the save's own check, so a request made against an older version would otherwise be answered 200 instead of 409.
    /// </summary>
    private async Task<Result<CustomRole>> StoredAsync(string code, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var role = (await store.CustomRolesAsync(cancellationToken).ConfigureAwait(false)).Single(r => r.Code == code);
        return RecordVersions.Matches(role.Version, expectedVersion) ? role : RecordVersions.Conflict;
    }

    public async Task<Result<RoleView>> ChangeFieldLevelsAsync(string code, ChangeFieldLevels command, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var loaded = await CurrentAsync(code, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!loaded.IsSuccess)
        {
            return loaded.Error;
        }

        var (roles, current) = loaded.Value;
        var catalog = directory.Catalog;
        var defaults = current.IsDefault
            ? TenantRoles.EffectiveDefaultLevels(catalog, code, null)
            : TenantRoles.EffectiveCustomLevels(catalog, new Dictionary<string, FieldAccess>());
        var levels = ValidLevels(command.FieldLevels, null, []);
        if (!levels.IsSuccess)
        {
            return levels.Error;
        }

        var after = defaults.ToDictionary(f => f.Key, f => levels.Value.GetValueOrDefault(f.Key, f.Value), StringComparer.Ordinal);
        if (StepUpFor(current, current with { FieldLevels = after }) is { } refused)
        {
            return refused;
        }

        var change = new LevelChange(code, current) { Defaults = defaults, After = after, Levels = levels.Value, ExpectedVersion = expectedVersion };
        var changed = current.IsDefault
            ? await ChangeDefaultLevelsAsync(change, cancellationToken).ConfigureAwait(false)
            : await ChangeCustomLevelsAsync(change, cancellationToken).ConfigureAwait(false);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        return changed.Value ? await SavedAsync(code, roles, cancellationToken).ConfigureAwait(false) : current;
    }

    /// <summary>A role's field levels as asked (<c>Levels</c>), as they will be (<c>After</c>), and the catalogue's defaults.</summary>
    private sealed record LevelChange(string Code, RoleView Current)
    {
        public required Dictionary<string, FieldAccess> Defaults { get; init; }

        public required IReadOnlyDictionary<string, FieldAccess> After { get; init; }

        public required IReadOnlyDictionary<string, FieldAccess> Levels { get; init; }

        /// <summary>The version the administrator looked at (<c>If-Match</c>).</summary>
        public required uint? ExpectedVersion { get; init; }
    }

    /// <summary>
    /// A default role keeps its catalogue levels; only what differs is stored, so a later change of a catalogue default
    /// still applies elsewhere. The stored settings decide the version (none yet is version 0), not the cached list.
    /// </summary>
    private async Task<Result<bool>> ChangeDefaultLevelsAsync(LevelChange change, CancellationToken cancellationToken)
    {
        var settings = (await store.DefaultRoleSettingsAsync(cancellationToken).ConfigureAwait(false)).SingleOrDefault(s => s.Role == change.Code);
        if (!RecordVersions.Matches(settings?.Version ?? 0, change.ExpectedVersion))
        {
            return RecordVersions.Conflict;
        }

        if (settings is null)
        {
            settings = DefaultRoleSettings.For(clock, Tenant, change.Code);
            store.Add(settings);
        }

        var overrides = change.After.Where(f => f.Value != change.Defaults[f.Key]).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        return settings.Change(clock, overrides, new EffectiveLevels(change.Current.FieldLevels, change.After), caller.Subject);
    }

    /// <summary>A custom role's levels; the stored row decides the version, as for any change of the role.</summary>
    private async Task<Result<bool>> ChangeCustomLevelsAsync(LevelChange change, CancellationToken cancellationToken)
    {
        var stored = await StoredAsync(change.Code, change.ExpectedVersion, cancellationToken).ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return stored.Error;
        }

        var role = stored.Value;
        return role.Change(clock, new RoleDraft(role.Name, role.Description, role.Permissions, change.Levels), caller.Subject);
    }

    public async Task<Result<bool>> DeleteAsync(string code, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        var loaded = await CurrentAsync(code, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!loaded.IsSuccess)
        {
            return loaded.Error;
        }

        var current = loaded.Value.Current;

        if (current.IsDefault)
        {
            return Error.BusinessRule("identity.default_role_undeletable", "Default roles cannot be deleted.");
        }

        if (current.Privileged && StepUp.Check(caller, clock) is { } refused)
        {
            return refused;
        }

        if (await store.IsHeldAsync(code, cancellationToken).ConfigureAwait(false))
        {
            return Error.Conflict("identity.role_in_use", "Some users hold this role: give them another role first.");
        }

        var role = (await store.CustomRolesAsync(cancellationToken).ConfigureAwait(false)).Single(r => r.Code == code);
        role.Delete(clock, caller.Subject);
        store.Remove(role);
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsSuccess)
        {
            cache.ForgetTenant(Tenant);
        }

        return saved;
    }

    private static readonly RoleView Empty = new()
    {
        Code = string.Empty,
        IsDefault = false,
        Office = false,
        Privileged = false,
        Permissions = new HashSet<string>(),
        FieldLevels = new Dictionary<string, FieldAccess>(),
    };

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Roles need a tenant.");

    /// <summary>The company's roles and the one changed: 404 when unknown, 409 when not the version the administrator looked at (If-Match, H-C1).</summary>
    private async Task<Result<(TenantRoles Roles, RoleView Current)>> CurrentAsync(string code, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (roles.Find(code) is not { } current)
        {
            return NotFound;
        }

        // The save checks the version again against a race.
        return RecordVersions.Matches(current.Version, expectedVersion) ? (roles, current) : RecordVersions.Conflict;
    }

    /// <summary>The role a new one copies, or none; an unknown one is refused.</summary>
    private static Result<RoleView?> BasisOf(TenantRoles roles, string? basedOn)
    {
        if (basedOn is null)
        {
            return Result.Success<RoleView?>(null);
        }

        return roles.Find(basedOn) is { } basis ? basis : Error.Validation("identity.role_unknown", "The role to copy does not exist.");
    }

    /// <summary>The levels parsed, then the permissions and fields checked against the catalogue.</summary>
    private Result<IReadOnlyDictionary<string, FieldAccess>> ValidLevels(
        IReadOnlyDictionary<string, string>? given, IReadOnlyDictionary<string, FieldAccess>? basis, IEnumerable<string> permissions)
    {
        var levels = Levels(given, basis);
        if (!levels.IsSuccess)
        {
            return levels;
        }

        return Check(permissions, levels.Value) is { } invalid ? invalid : levels;
    }

    /// <summary>
    /// Saves, forgets cached access and, when the role became privileged or stopped being so, brings its holders'
    /// second factor in step (a newly privileged role ends their sessions).
    /// </summary>
    private async Task<Result<RoleView>> SavedAsync(string code, TenantRoles before, CancellationToken cancellationToken)
    {
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.IsSuccess)
        {
            return saved.Error;
        }

        cache.ForgetTenant(Tenant);
        var after = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var role = after.Find(code)!;
        if (before.Find(code) is { } previous && previous.Privileged != role.Privileged)
        {
            foreach (var holder in await store.AccountHoldersAsync(code, cancellationToken).ConfigureAwait(false))
            {
                await mfa.ApplyAsync(holder, new MfaChange(holder.RequiresMfa(before.Lookup), holder.RequiresMfa(after.Lookup), Retry: false), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return role;
    }

    /// <summary>Parsed levels (<c>hidden</c>, <c>masked</c>, <c>read</c>, <c>write</c>); left out: <paramref name="basis"/>.</summary>
    private static Result<IReadOnlyDictionary<string, FieldAccess>> Levels(
        IReadOnlyDictionary<string, string>? given, IReadOnlyDictionary<string, FieldAccess>? basis)
    {
        if (given is null)
        {
            return Result.Success<IReadOnlyDictionary<string, FieldAccess>>(new Dictionary<string, FieldAccess>(basis ?? new Dictionary<string, FieldAccess>(), StringComparer.Ordinal));
        }

        var levels = new Dictionary<string, FieldAccess>(StringComparer.Ordinal);
        foreach (var (field, text) in given)
        {
            if (LevelOf(text) is not { } level)
            {
                return Error.Validation("identity.field_level_invalid", $"'{text}' is not a field level (hidden, masked, read or write).");
            }

            levels[field] = level;
        }

        return levels;
    }

    /// <summary>A level by name; a number is refused even when it would parse as one.</summary>
    private static FieldAccess? LevelOf(string text)
    {
        if (int.TryParse(text, out _))
        {
            return null;
        }

        return Enum.TryParse<FieldAccess>(text, ignoreCase: true, out var level) && Enum.IsDefined(level) ? level : null;
    }

    private Error? Check(IEnumerable<string> permissions, IReadOnlyDictionary<string, FieldAccess> levels)
    {
        if (permissions.FirstOrDefault(p => directory.Catalog.Permission(p) is null) is { } unknown)
        {
            return Error.Validation("identity.permission_unknown", $"'{unknown}' is not a permission of this platform.");
        }

        return levels.Keys.FirstOrDefault(f => directory.Catalog.SensitiveField(f) is null) is { } field
            ? Error.Validation("identity.field_unknown", $"'{field}' is not a sensitive field of this platform.")
            : null;
    }

    /// <summary>A role may only gain a privileged permission its author holds tenant-wide.</summary>
    private Error? Escalation(IEnumerable<string> permissions) =>
        permissions.Any(p => directory.Catalog.Permission(p)!.Privileged && !caller.Current.ScopeOf(p).TenantWide)
            ? Error.Forbidden("identity.escalation", "You cannot give a role rights you do not have yourself.")
            : null;

    private RoleView Effective(IEnumerable<string> permissions, IReadOnlyDictionary<string, FieldAccess> levels) =>
        Empty with
        {
            Permissions = permissions.ToHashSet(StringComparer.Ordinal),
            FieldLevels = TenantRoles.EffectiveCustomLevels(directory.Catalog, levels),
        };

    /// <summary>Step-up when the change touches a privileged permission or raises a field to read or write.</summary>
    private Error? StepUpFor(RoleView before, RoleView after)
    {
        var catalog = directory.Catalog;
        var permissionChange = before.Permissions.Except(after.Permissions).Concat(after.Permissions.Except(before.Permissions))
            .Any(p => catalog.Permission(p)?.Privileged == true);
        var raised = after.FieldLevels.Any(f => f.Value >= FieldAccess.Read && f.Value > before.FieldLevels.GetValueOrDefault(f.Key, FieldAccess.Hidden));
        return permissionChange || raised ? StepUp.Check(caller, clock) : null;
    }
}
