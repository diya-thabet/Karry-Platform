using System.Reflection;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.ArchitectureTests;

/// <summary>
/// Type-level rules on the compiled product assemblies (deferred from P1.2 to the first real module, P1.5). Plain
/// reflection: same power as a rule library for these rules, one dependency fewer. Each rule returns violations.
/// </summary>
public static partial class TypeRules
{
    private static readonly string[] InfrastructureAssemblyPrefixes = ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql"];

    /// <summary>Every Karry product assembly the host loads (modules, kernel, building blocks).</summary>
    public static IReadOnlyList<Assembly> ProductAssemblies()
    {
        var directory = AppContext.BaseDirectory;
        return Directory.GetFiles(directory, "Karry.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith("Tests", StringComparison.Ordinal) && name != "Karry.Testing")
            .Select(name => Assembly.Load(name!))
            .ToList();
    }

    /// <summary>
    /// The audit viewer filters the ledger by what each event is about (ADR-0029 §1): every named event declares its
    /// subject, and the property it names exists.
    /// </summary>
    public static IEnumerable<string> DomainEventsNameTheirAuditSubject(IEnumerable<Type> types) =>
        types.Where(t => IsConcreteEvent(t) && t.GetCustomAttribute<EventTypeAttribute>() is not null).SelectMany(AuditSubjectProblems);

    private static IEnumerable<string> AuditSubjectProblems(Type type)
    {
        if (type.GetCustomAttribute<AuditSubjectAttribute>() is not { } subject)
        {
            yield return $"{type.FullName}: domain event without [AuditSubject(\"entity\", nameof(Id))].";
            yield break;
        }

        var idType = type.GetProperty(subject.IdProperty)?.PropertyType;
        if (idType is null)
        {
            yield return $"{type.FullName}: [AuditSubject] names {subject.IdProperty}, which the event does not have.";
        }
        else if (!IsSubjectId(idType))
        {
            // Anything else is stored through ToString(), e.g. "ThingId { Value = … }": the viewer could never match it.
            yield return $"{type.FullName}: [AuditSubject] property {subject.IdProperty} is a {idType.Name}; use a Guid or a string.";
        }

        if (subject.Site is { } site && !IsGuid(type.GetProperty(site)?.PropertyType))
        {
            yield return $"{type.FullName}: [AuditSubject] names {site} as its site, which is not a Guid property of the event.";
        }
    }

    /// <summary>What the audit viewer can match a subject by: a Guid or a string.</summary>
    private static bool IsSubjectId(Type type) => IsGuid(type) || type == typeof(string);

    private static bool IsGuid(Type? type) => type == typeof(Guid) || type == typeof(Guid?);

    private static bool IsConcreteEvent(Type type) => typeof(DomainEvent).IsAssignableFrom(type) && !type.IsAbstract;

    /// <summary>Events are stored and dispatched by name: a missing, malformed, foreign-prefixed or duplicate name breaks delivery.</summary>
    public static IEnumerable<string> DomainEventsHaveStableUniqueTypeNames(IEnumerable<Type> types)
    {
        var seen = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var type in types.Where(IsConcreteEvent))
        {
            foreach (var problem in EventTypeProblems(type, seen))
            {
                yield return problem;
            }
        }
    }

    /// <summary>The event's name is readable, present, well formed, of its module, and not taken by an earlier event.</summary>
    private static IEnumerable<string> EventTypeProblems(Type type, Dictionary<string, Type> seen)
    {
        var (name, invalid) = ReadEventType(type);
        if (invalid is not null)
        {
            yield return $"{type.FullName}: invalid [EventType]: {invalid}";
            yield break;
        }

        if (name is null)
        {
            yield return $"{type.FullName}: domain event without [EventType(\"module.event.v1\")].";
            yield break;
        }

        if (!EventNamePattern().IsMatch(name))
        {
            yield return $"{type.FullName}: event type '{name}' must look like 'module.event_name.v1'.";
        }

        if (ModuleOf(type) is { } module && !name.StartsWith(module + ".", StringComparison.Ordinal))
        {
            yield return $"{type.FullName}: event type '{name}' must start with its module '{module}.'.";
        }

        if (!seen.TryAdd(name, type))
        {
            yield return $"{type.FullName}: event type '{name}' is also used by {seen[name].FullName}.";
        }
    }

    /// <summary>The attribute validates its own format when it is read: report that instead of crashing the rule.</summary>
    private static (string? Name, string? Invalid) ReadEventType(Type type)
    {
        try
        {
            return (type.GetCustomAttribute<EventTypeAttribute>()?.Name, null);
        }
        catch (ArgumentException ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>Aggregates change only through their methods (invariants, events): no public setter or init.</summary>
    public static IEnumerable<string> AggregatesHaveNoPublicSetters(IEnumerable<Type> types) =>
        from type in types
        where IsAggregate(type) && !type.IsAbstract
        from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        where property.SetMethod is { IsPublic: true }
        select $"{type.FullName}.{property.Name}: aggregates must not expose a public setter.";

    /// <summary>The tenant of a row is fixed when it is created; nobody can move it to another tenant afterwards.</summary>
    public static IEnumerable<string> TenantIdIsNeverPubliclySettable(IEnumerable<Type> types) =>
        from type in types
        where typeof(ITenantOwned).IsAssignableFrom(type) && type.IsClass
        let property = type.GetProperty(nameof(ITenantOwned.TenantId), BindingFlags.Public | BindingFlags.Instance)
        where property?.SetMethod is { IsPublic: true } setter && !IsInitOnly(setter)
        select $"{type.FullName}.TenantId: must not have a public setter (init or private set only).";

    /// <summary>Domain and kernel assemblies must not even load infrastructure (transitive references included).</summary>
    public static IEnumerable<string> DomainAssembliesReferenceNoInfrastructure(IEnumerable<Assembly> assemblies) =>
        from assembly in assemblies
        let name = assembly.GetName().Name!
        where name.EndsWith(".Domain", StringComparison.Ordinal) || name == "Karry.SharedKernel"
        from reference in assembly.GetReferencedAssemblies()
        where InfrastructurePackagePrefix(reference.Name) is not null
        select $"{name} references {reference.Name}: domain code must stay free of infrastructure.";

    /// <summary>
    /// The API description names each schema after its type alone (OpenAPI, api-standards.md): two public request or response
    /// types of the same name in different modules would share one schema, and the generated client would carry the
    /// wrong shape for one of them. Every <c>*Request</c>, <c>*Response</c> and <c>*Input</c> name is unique.
    /// </summary>
    public static IEnumerable<string> ApiSchemaNamesAreUnique(IEnumerable<Type> types) =>
        from type in types
        where IsSchemaCandidate(type) && ApiSchemaSuffixes.Any(suffix => type.Name.EndsWith(suffix, StringComparison.Ordinal))
        group type by type.Name into named
        where named.Count() > 1
        select $"{named.Key}: one API schema name for {string.Join(", ", named.Select(t => t.FullName).Order(StringComparer.Ordinal))}; rename one.";

    private static readonly string[] ApiSchemaSuffixes = ["Response", "Request", "Input"];

    /// <summary>A public, closed, instantiable type (static classes are abstract and sealed).</summary>
    private static bool IsSchemaCandidate(Type type) =>
        (type.IsPublic || type.IsNestedPublic) && !type.IsGenericTypeDefinition && !(type.IsAbstract && type.IsSealed);

    private static string? InfrastructurePackagePrefix(string? name) =>
        InfrastructureAssemblyPrefixes.FirstOrDefault(prefix => name?.StartsWith(prefix, StringComparison.Ordinal) == true);

    private static bool IsAggregate(Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AggregateRoot<>))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInitOnly(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");

    /// <summary><c>Karry.Modules.Tenancy.Domain</c> → <c>tenancy</c>; null outside modules.</summary>
    private static string? ModuleOf(Type type)
    {
        var parts = type.Assembly.GetName().Name!.Split('.');
        return parts is ["Karry", "Modules", var module, ..] ? module.ToLowerInvariant() : null;
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(\\.[a-z][a-z0-9_]*)+\\.v[1-9][0-9]*$")]
    private static partial Regex EventNamePattern();
}
