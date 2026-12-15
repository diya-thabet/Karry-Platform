import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState } from "@karry/ui";
import { useAccess } from "../app/api";
import { BaselineDialog } from "./BaselineDialog";
import { DueChip } from "./DueChips";
import { PlansManagePermission, type DueItem } from "./plans";

/** What is left of a task on a machine: the use and the days, whichever count. */
function Left({ item }: { item: DueItem }) {
  const { t, i18n } = useTranslation();
  const number = new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 });
  const parts = [
    item.useLeft === null || item.useLeft === undefined ? null : t("portal.plans.leftUse", { amount: number.format(Number(item.useLeft)), unit: t(item.unit === "km" ? "portal.plans.short.km" : "portal.plans.short.hours") }),
    item.daysLeft === null || item.daysLeft === undefined ? null : t("portal.plans.leftDays", { days: number.format(Number(item.daysLeft)) }),
  ];
  return <>{parts.filter((part) => part !== null).join(" · ") || "—"}</>;
}

/** The tasks of the plans on each machine, the most urgent first (US-P4-MNT-07 AC2). */
export function DueTable({ items, loading }: { items: readonly DueItem[]; loading: boolean }) {
  const { t, i18n } = useTranslation();
  const { can } = useAccess();
  const [setting, setSetting] = useState<DueItem | null>(null);
  const day = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(value));

  return (
    <>
      <DataTable<DueItem>
        caption={t("portal.plans.dueTitle")}
        rows={[...items]}
        rowKey={(item) => `${item.taskId}:${item.assetId}`}
        loading={loading}
        empty={<EmptyState title={t("portal.plans.dueNone")} />}
        columns={[
          { key: "machine", header: t("portal.workOrders.machine"), cell: (item) => <Link to="/assets/$assetId" params={{ assetId: item.assetId }} className="text-primary underline-offset-4 hover:underline" translate="no">{item.assetCode}</Link> },
          { key: "task", header: t("portal.plans.task"), cell: (item) => <span><span className="font-medium">{item.taskName}</span> <span className="text-sm text-text-muted">{item.planName}</span></span> },
          { key: "state", header: t("portal.workOrders.state"), cell: (item) => <DueChip item={item} /> },
          { key: "left", header: t("portal.plans.left"), cell: (item) => <Left item={item} /> },
          { key: "since", header: t("portal.plans.since"), cell: (item) => (item.since ? day(item.since) : "—") },
          {
            key: "actions",
            header: t("portal.plans.work"),
            cell: (item) => item.openWorkOrderId
              ? <Link to="/maintenance/work-orders/$workOrderId" params={{ workOrderId: item.openWorkOrderId }} className="text-primary underline-offset-4 hover:underline">{t("portal.plans.openWork")}</Link>
              : can(PlansManagePermission) && <Button variant="ghost" onClick={() => { setSetting(item); }}>{t("portal.plans.lastDone")}</Button>,
          },
        ]}
      />
      {setting && <BaselineDialog item={setting} close={() => { setSetting(null); }} />}
    </>
  );
}
