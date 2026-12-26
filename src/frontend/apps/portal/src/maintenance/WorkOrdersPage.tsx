import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, PageHeader, SelectField } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature } from "./api";
import { PriorityChip, WorkOrderStatusChip } from "./WorkOrderChips";
import { WorkOrdersRequestPermission, workOrderStatuses, useWorkOrders, type WorkOrder } from "./workOrders";

const any = "any";

/** US-P4-MNT-08: the work orders of one's sites, the newest first. */
export function WorkOrdersPage() {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <WorkOrders />
    </FeatureGate>
  );
}

function WorkOrders() {
  const { t, i18n } = useTranslation();
  const { can } = useAccess();
  const [status, setStatus] = useState("");
  const orders = useWorkOrders({ status, assetId: "" });
  const day = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(value));

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.nav.maintenance") }]} />}
        title={t("portal.workOrders.title")}
        description={t("portal.workOrders.description")}
        actions={can(WorkOrdersRequestPermission) && (
          <Button asChild>
            <Link to="/maintenance/work-orders/new">{t("portal.workOrders.new")}</Link>
          </Button>
        )}
      />
      <SelectField label={t("portal.workOrders.state")} value={status || any} onValueChange={(value) => { setStatus(value === any ? "" : value); }}
        options={[{ value: any, label: t("portal.workOrders.anyState") }, ...workOrderStatuses.map((value) => ({ value, label: t(`portal.workOrders.status.${value}`) }))]} />
      {orders.data?.more && <p role="status" className="text-text-muted">{t("portal.workOrders.more", { count: orders.data.items.length })}</p>}
      <DataTable<WorkOrder>
        caption={t("portal.workOrders.title")}
        rows={orders.data?.items ?? []}
        rowKey={(order) => order.id}
        loading={orders.isPending && orders.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.workOrders.none")} />}
        columns={[
          {
            key: "number",
            header: t("portal.workOrders.number"),
            cell: (order) => (
              <Link to="/maintenance/work-orders/$workOrderId" params={{ workOrderId: order.id }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">
                {order.number}
              </Link>
            ),
          },
          { key: "machine", header: t("portal.workOrders.machine"), cell: (order) => <span translate="no">{order.assetCode}</span> },
          { key: "description", header: t("portal.workOrders.what"), cell: (order) => order.description },
          { key: "type", header: t("portal.workOrders.type"), cell: (order) => t(`portal.workOrders.type.${order.type}`) },
          { key: "priority", header: t("portal.workOrders.priority"), cell: (order) => <PriorityChip order={order} /> },
          { key: "state", header: t("portal.workOrders.state"), cell: (order) => <WorkOrderStatusChip order={order} /> },
          { key: "requested", header: t("portal.workOrders.requestedOn"), cell: (order) => day(order.requestedAt) },
        ]}
      />
    </div>
  );
}
