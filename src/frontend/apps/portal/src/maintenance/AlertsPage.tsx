import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Checkbox, DataTable, EmptyState, PageHeader, StatusChip, type Status } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { AlertActions } from "./AlertActions";
import { AlertsManagePermission, late, useAlerts, type Alert } from "./alerts";
import { MaintenanceFeature } from "./api";
import { BufferForm } from "./BufferForm";

const tones: Partial<Record<string, Status>> = { open: "warning", acknowledged: "pending", ordered: "pending", received: "ok", closed: "ok" };

/** US-P4-MNT-12: the parts to order on one's sites, the most urgent first. */
export function AlertsPage() {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <Alerts />
    </FeatureGate>
  );
}

function Alerts() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [includeFinished, setIncludeFinished] = useState(false);
  const alerts = useAlerts(includeFinished);

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.nav.maintenance") }]} />}
        title={t("portal.alerts.title")}
        description={t("portal.alerts.description")}
      />
      <BufferForm />
      <Checkbox label={t("portal.alerts.includeFinished")} checked={includeFinished} onChange={(event) => { setIncludeFinished(event.currentTarget.checked); }} className="self-start" />
      <DataTable<Alert>
        caption={t("portal.alerts.title")}
        rows={alerts.data ?? []}
        rowKey={(alert) => alert.id}
        loading={alerts.isPending && alerts.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.alerts.none")} />}
        columns={[
          { key: "part", header: t("portal.alerts.part"), cell: (alert) => <PartCell alert={alert} /> },
          { key: "orderBy", header: t("portal.alerts.orderBy"), cell: (alert) => <OrderByCell alert={alert} /> },
          { key: "left", header: t("portal.alerts.left"), cell: (alert) => <LeftCell alert={alert} /> },
          { key: "supplier", header: t("portal.alerts.supplier"), cell: (alert) => <SupplierCell alert={alert} /> },
          { key: "state", header: t("portal.alerts.state"), cell: (alert) => <StateCell alert={alert} /> },
          ...(can(AlertsManagePermission) ? [{ key: "actions", header: t("portal.alerts.actions"), cell: (alert: Alert) => <AlertActions alert={alert} /> }] : []),
        ]}
      />
    </div>
  );
}

function PartCell({ alert }: { alert: Alert }) {
  const { figures } = alert;
  return (
    <span className="flex flex-col gap-0.5" translate="no">
      <span className="font-semibold">{figures.partName}</span>
      <Link to="/assets/$assetId" params={{ assetId: figures.assetId }} className="text-primary underline-offset-4 hover:underline">{figures.assetCode}</Link>
      <span className="text-sm text-text-muted">{figures.position}</span>
    </span>
  );
}

function OrderByCell({ alert }: { alert: Alert }) {
  const { t, i18n } = useTranslation();
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(alert.figures.orderBy));
  return (
    <span className="flex flex-col items-start gap-1">
      {day}
      {late(alert, new Date().toISOString().slice(0, 10)) && <StatusChip status="error">{t("portal.alerts.late")}</StatusChip>}
    </span>
  );
}

function LeftCell({ alert }: { alert: Alert }) {
  const { t } = useTranslation();
  const { figures } = alert;
  const lead = figures.leadTimeDays === null || figures.leadTimeDays === undefined
    ? t("portal.alerts.leadUnknown")
    : t("portal.alerts.lead", { days: String(figures.leadTimeDays) });
  return (
    <span className="flex flex-col gap-0.5">
      <span>{t("portal.alerts.days", { days: String(figures.daysLeft) })}</span>
      {figures.estimated && <span className="text-sm text-text-muted">{t("portal.alerts.estimated")}</span>}
      <span className="text-sm text-text-muted">{lead}</span>
    </span>
  );
}

function SupplierCell({ alert }: { alert: Alert }) {
  const { t } = useTranslation();
  const { supplier, partNumbers } = alert.figures;
  return (
    <span className="flex flex-col gap-0.5" translate="no">
      <span>{supplier ?? t("portal.alerts.supplierUnknown")}</span>
      <span className="text-sm text-text-muted">{partNumbers.join(", ")}</span>
    </span>
  );
}

function StateCell({ alert }: { alert: Alert }) {
  const { t } = useTranslation();
  return (
    <span className="flex flex-col items-start gap-1">
      <StatusChip status={tones[alert.status] ?? "pending"}>{t(`portal.alerts.status.${alert.status}`)}</StatusChip>
      {alert.orderReference && <span className="text-sm text-text-muted" translate="no">{alert.orderReference}</span>}
      {alert.dismissReason && <span className="text-sm text-text-muted">{alert.dismissReason}</span>}
      {alert.inStock && <span className="text-sm text-text-muted">{t("portal.alerts.inStock")}</span>}
    </span>
  );
}
