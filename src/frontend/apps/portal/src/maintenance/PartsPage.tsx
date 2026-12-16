import { Link } from "@tanstack/react-router";
import { InstallationsReadPermission } from "./installed";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, DataTable, EmptyState, PageHeader } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { AlertsReadPermission } from "./alerts";
import { WorkOrdersReadPermission } from "./workOrders";
import { MaintenanceFeature, MaintenanceManagePermission, useParts, usePartText, type Part } from "./api";
import { PartStatus } from "./PartStatus";

/** The company's catalogue of wear parts (US-P4-MNT-01). */
export function PartsPage() {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <Parts />
    </FeatureGate>
  );
}

function Parts() {
  const { t } = useTranslation();
  const [includeArchived, setIncludeArchived] = useState(false);
  const parts = useParts(includeArchived);

  return (
    <div className="flex flex-col gap-4">
      <PageHeader title={t("portal.maintenance.title")} actions={<PartsActions />} />
      <Checkbox label={t("portal.maintenance.includeArchived")} checked={includeArchived} onChange={(e) => { setIncludeArchived(e.target.checked); }} className="self-start" />
      <PartsTable parts={parts.data ?? []} loading={parts.isPending && parts.fetchStatus !== "idle"} />
    </div>
  );
}

function PartsActions() {
  const { t } = useTranslation();
  const { can } = useAccess();

  return (
    <div className="flex flex-wrap gap-2">
      {can(InstallationsReadPermission) && (
        <Button asChild variant="secondary">
          <Link to="/maintenance/overview">{t("portal.overview.title")}</Link>
        </Button>
      )}
      {can(InstallationsReadPermission) && (
        <Button asChild variant="secondary">
          <Link to="/maintenance/stops">{t("portal.stops.title")}</Link>
        </Button>
      )}
      {can(WorkOrdersReadPermission) && (
        <Button asChild variant="secondary">
          <Link to="/maintenance/work-orders">{t("portal.workOrders.title")}</Link>
        </Button>
      )}
      {can(WorkOrdersReadPermission) && (
        <Button asChild variant="secondary">
          <Link to="/maintenance/plans">{t("portal.plans.title")}</Link>
        </Button>
      )}
      {can(AlertsReadPermission) && (
        <Button asChild variant="secondary">
          <Link to="/maintenance/alerts">{t("portal.alerts.title")}</Link>
        </Button>
      )}
      {can(MaintenanceManagePermission) && (
        <>
          <Button asChild variant="secondary">
            <Link to="/maintenance/parts/library">{t("portal.maintenance.fromLibrary")}</Link>
          </Button>
          <Button asChild>
            <Link to="/maintenance/parts/new">{t("portal.maintenance.new")}</Link>
          </Button>
        </>
      )}
    </div>
  );
}

function PartsTable({ parts, loading }: { parts: Part[]; loading: boolean }) {
  const { t } = useTranslation();
  const text = usePartText();

  return (
    <DataTable<Part>
      caption={t("portal.maintenance.title")}
      rows={parts}
      rowKey={(part) => part.id}
      loading={loading}
      empty={<EmptyState title={t("portal.maintenance.none")} />}
      columns={[
        {
          key: "name",
          header: t("portal.maintenance.name"),
          cell: (part) => (
            <Link to="/maintenance/parts/$partId" params={{ partId: part.id }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">
              {part.sheet.name}
            </Link>
          ),
        },
        { key: "category", header: t("portal.maintenance.category"), cell: (part) => t(`portal.maintenance.category.${part.sheet.category}`) },
        { key: "machines", header: t("portal.maintenance.machines"), cell: (part) => text.machines(part.sheet.assetTypes) },
        { key: "lives", header: t("portal.maintenance.lives"), cell: (part) => text.lives(part.sheet.lives) },
        { key: "criticality", header: t("portal.maintenance.criticality"), cell: (part) => part.sheet.criticality },
        { key: "status", header: t("portal.maintenance.status"), cell: (part) => <PartStatus part={part} /> },
      ]}
    />
  );
}
