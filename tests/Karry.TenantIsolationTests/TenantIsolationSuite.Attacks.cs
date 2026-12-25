using Karry.Testing;

namespace Karry.TenantIsolationTests;

/// <summary>Who attacks, and which of tenant A's values each route is called with: a new route parameter goes here.</summary>
public sealed partial class TenantIsolationSuite
{
    /// <summary>Tenant B's attacker, signed in just now (any step-up is satisfied).</summary>
    private string RecentAttacker() =>
        TestTokens.Create(IsolationHost.AttackerSubject,
            (Karry.BuildingBlocks.Tenancy.TenantResolutionMiddleware.TenantClaim, host.B.Id.ToString()),
            (Karry.BuildingBlocks.Authorization.PermissionMiddleware.AuthTimeClaim,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Route values that point at tenant A's resources; a new parameter must be added here (and seeded).</summary>
    private (string Path, bool TargetsA) Fill(string template)
    {
        var path = template;
        var targetsA = false;
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(template, "{([^}:]+)[^}]*}"))
        {
            var value = AttackValue(match.Groups[1].Value, template)
                ?? throw new InvalidOperationException($"No attack value for route parameter '{match.Groups[1].Value}' in {template}: add one pointing at tenant A's data.");
            path = path.Replace(match.Value, Uri.EscapeDataString(value), StringComparison.Ordinal);
            targetsA |= !CatalogueParameters.Contains(match.Groups[1].Value);
        }

        return (path, targetsA);
    }

    /// <summary>
    /// Parameters that name a catalogue entry shared by every tenant (an import kind), not a resource of A: B gets its own
    /// answer (200), and the body check below still proves none of A's values are in it.
    /// </summary>
    private static readonly HashSet<string> CatalogueParameters = new(StringComparer.Ordinal) { "kind", "assetType", "rule", "recordType", "noticeType", "channel", "libraryKey" };

    /// <summary>A's value for a route parameter: a route-specific one first, then A's record of that name; null for a parameter the suite does not attack.</summary>
    private string? AttackValue(string parameter, string template) =>
        RouteValues().FirstOrDefault(r => r.Parameter == parameter && template.Contains(r.Route, StringComparison.Ordinal)).Value
        ?? RecordValues().GetValueOrDefault(parameter);

    /// <summary>Values that depend on the route, first match wins.</summary>
    private (string Parameter, string Route, string Value)[] RouteValues() =>
    [
        ("id", "/api/v1/identity/users/", host.AUser.Id.ToString()),
        ("id", "/api/v1/identity/devices/", host.ADevice.ToString()),
        ("id", "/support", host.ASupportSession.ToString()),
        ("effectiveFrom", "/api/v1/organization/sites/", IsolationHost.AShiftDate),
        ("date", "/api/v1/organization/sites/", IsolationHost.AShiftDate),
        // A record type of the catalogue: B reads and publishes its own policy of it, never A's (ReviewPoliciesTests).
        ("recordType", "/api/v1/verification/", "fieldops.shift_entry"),
        // A rule of the catalogue: B reads and sets its own settings of it, never A's (RuleSettingsApiTests checks A's stay).
        ("rule", "/api/v1/integrity/", "RULE-FO-04"),
        // A notice type and channel of the catalogue: B sets its own rule switch and its own person's choice, never A's.
        ("noticeType", "/api/v1/notifications/", "asset.unsafe"),
        ("channel", "/api/v1/notifications/", "push"),
        // A template lists the caller's own values (e.g. site codes): B gets its own, never A's (see CatalogueParameters).
        ("kind", "/api/v1/imports/", "assets"),
        ("effectiveFrom", "/api/v1/materials/", IsolationHost.AShiftDate),
        ("code", "/api/v1/identity/roles/", host.ARole),
        ("key", "/api/v1/flags/", "portal.usage-banner"), // a real flag, so the change would apply
    ];

    /// <summary>A's records by parameter name, for any route.</summary>
    private Dictionary<string, string> RecordValues() => new(StringComparer.Ordinal)
    {
        ["siteId"] = host.ASite.ToString(),
        ["materialId"] = host.AMaterial.ToString(),
        ["componentTypeId"] = host.AComponentType.ToString(),
        ["warehouseId"] = host.AWarehouse.ToString(),
        ["dutyId"] = host.AKeeperDuty.ToString(),
        ["stockItemId"] = host.AStockItem.ToString(),
        ["receiptId"] = host.AReceipt.ToString(),
        ["issueId"] = host.AIssue.ToString(),
        ["openingId"] = host.AOpening.ToString(),
        ["signedIssueId"] = host.ASignedIssue.ToString(),
        ["signedDeliveryId"] = host.ASignedDelivery.ToString(),
        ["transferId"] = host.ATransfer.ToString(),
        ["adjustmentId"] = host.AnAdjustment.ToString(),
        ["binId"] = host.ABin.ToString(),
        ["installationId"] = host.AInstallation.ToString(),
        ["alertId"] = host.AAlert.ToString(),
        ["workOrderId"] = host.AWorkOrder.ToString(),
        ["planId"] = host.APlan.ToString(),
        ["downtimeId"] = host.ADowntime.ToString(),
        // A key of the shipped library: B takes it into its own catalogue, never A's.
        ["libraryKey"] = "jaw-plates",
        ["customerId"] = host.ACustomer.ToString(),
        ["productId"] = host.AProduct.ToString(),
        ["priceListId"] = host.APriceList.ToString(),
        ["orderId"] = host.AOrder.ToString(),
        ["haulerId"] = host.AHauler.ToString(),
        ["truckId"] = host.ATruck.ToString(),
        ["storageId"] = host.AStorage.ToString(),
        ["reportId"] = host.AReport.ToString(),
        ["exportId"] = host.AExport.ToString(),
        ["otherUseId"] = host.AOtherUse.ToString(),
        ["blockId"] = host.ANumberBlock.ToString(),
        ["ticketId"] = host.ATicket.ToString(),
        ["reversalId"] = host.AReversal.ToString(),
        ["closeId"] = host.AClose.ToString(),
        ["assetId"] = host.AAsset.ToString(),
        ["meterId"] = host.AMeter.ToString(),
        ["importId"] = host.AImport.ToString(),
        ["envelopeId"] = host.AEnvelope.ToString(),
        ["entryId"] = host.AEntry.ToString(),
        ["holdId"] = host.AHold.ToString(),
        ["itemId"] = host.AReviewItem.ToString(),
        ["notificationId"] = host.ANotification.ToString(),
        ["flagId"] = host.AFlag.ToString(),
        ["caseId"] = host.ACase.ToString(),
        // A meter event photo of A (the seeded event names it): B never reads it.
        ["sha256"] = new string('a', 64),
        // A catalogue value, as an import kind: B gets its own checklist of that type, never A's.
        ["assetType"] = IsolationHost.AChecklistType,
        ["label"] = "KRY1:" + IsolationHost.ALabelToken,
        ["id"] = host.A.Id.ToString(),
        ["tenantId"] = host.A.Id.ToString(),
        ["slug"] = host.A.Slug,
    };
}
