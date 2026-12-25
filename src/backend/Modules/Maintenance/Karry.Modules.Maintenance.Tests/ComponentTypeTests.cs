using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>A part in the company's catalogue: made, changed, taken out and put back (US-P4-MNT-01).</summary>
[Trait("Story", "US-P4-MNT-01")]
public sealed class ComponentTypeTests
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));

    private static ComponentSheet Sheet(string name = "Filtre à huile", bool unconfirmed = false) => new()
    {
        Name = name,
        Category = "filter",
        AssetTypes = ["excavator"],
        Lives = [new RatedLife("hours", 250m)],
        Criticality = "B",
        Unconfirmed = unconfirmed,
    };

    private static ComponentType Filter(bool unconfirmed = false) =>
        ComponentType.Create(Clock, TenantId.From(Guid.NewGuid()), new ComponentDraft(Sheet(unconfirmed: unconfirmed)), "planner");

    [Fact]
    public void A_new_part_is_active_under_its_name_whatever_the_capitals_and_says_so_in_the_ledger()
    {
        var part = Filter();

        part.Status.Should().Be(ComponentStatus.Active);
        part.NameKey.Should().Be("FILTRE À HUILE");
        part.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ComponentTypeCreated>()
            .Which.Sheet.Name.Should().Be("Filtre à huile");
    }

    [Fact]
    public void A_change_keeps_what_was_before_and_the_same_sheet_again_records_nothing()
    {
        var part = Filter();
        part.ClearDomainEvents();

        part.Change(Clock, Sheet(), "planner").Value.Should().BeFalse();
        part.DomainEvents.Should().BeEmpty();

        part.Change(Clock, Sheet() with { LeadTimeDays = 7 }, "planner").Value.Should().BeTrue();
        var changed = part.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ComponentTypeChanged>().Which;
        (changed.Before.LeadTimeDays, changed.After.LeadTimeDays).Should().Be((null, 7));
    }

    [Fact]
    public void A_draft_is_confirmed_by_saving_it_as_it_is()
    {
        var part = Filter(unconfirmed: true);

        part.Change(Clock, Sheet(), "planner").Value.Should().BeTrue();

        part.Sheet.Unconfirmed.Should().BeFalse();
    }

    [Fact]
    public void An_archived_part_is_not_changed_until_restored()
    {
        var part = Filter();

        part.Archive(Clock, "planner").Should().BeTrue();
        part.Archive(Clock, "planner").Should().BeFalse();
        part.Change(Clock, Sheet("Autre"), "planner").Error.Should().Be(ComponentType.Archived);

        part.Restore(Clock, "planner").Should().BeTrue();
        part.Change(Clock, Sheet("Autre"), "planner").Value.Should().BeTrue();
    }
}
