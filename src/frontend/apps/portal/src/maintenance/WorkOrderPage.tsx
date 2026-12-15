import { Link } from "@tanstack/react-router";
import { CheckSquare, Square } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader } from "@karry/ui";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature } from "./api";
import { WorkCostsPanel } from "./WorkCostsPanel";
import { WorkReportPanel } from "./WorkReportPanel";
import { WorkOrderActions } from "./WorkOrderActions";
import { PriorityChip, WorkOrderStatusChip } from "./WorkOrderChips";
import { useMechanics, useWorkOrder, type WorkOrder } from "./workOrders";

/** One work order: what is asked, when it is planned and by whom, the checklist, and the steps one may take. */
export function WorkOrderPage({ workOrderId }: { workOrderId: string }) {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <Details workOrderId={workOrderId} />
    </FeatureGate>
  );
}

function Details({ workOrderId }: { workOrderId: string }) {
  const { t } = useTranslation();
  const found = useWorkOrder(workOrderId);
  const order = found.data;

  if (!order) {
    return found.isPending ? null : <EmptyState title={t("portal.workOrders.notFound")} />;
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.nav.maintenance") }, { to: "/maintenance/work-orders", label: t("portal.workOrders.title") }]} />}
        title={order.number}
        description={order.description}
        actions={<WorkOrderActions order={order} />}
      />
      <Facts order={order} />
      <Checklist order={order} />
      <WorkReportPanel order={order} />
      <WorkCostsPanel order={order} />
    </div>
  );
}

function Facts({ order }: { order: WorkOrder }) {
  const { t, i18n } = useTranslation();
  const mechanics = useMechanics(order.id);
  const names = new Map((mechanics.data?.planned ?? []).map((person) => [person.subject, person.name]));
  const at = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));
  const rows: [string, React.ReactNode][] = [
    [t("portal.workOrders.state"), <WorkOrderStatusChip key="s" order={order} />],
    [t("portal.workOrders.machine"), <Link key="m" to="/assets/$assetId" params={{ assetId: order.assetId }} className="text-primary underline-offset-4 hover:underline" translate="no">{order.assetCode}</Link>],
    [t("portal.workOrders.type"), t(`portal.workOrders.type.${order.type}`)],
    [t("portal.workOrders.priority"), <PriorityChip key="p" order={order} />],
    [t("portal.workOrders.downtimeAsked"), t(order.downtimeRequired ? "portal.workOrders.yes" : "portal.workOrders.no")],
    [t("portal.workOrders.requestedOn"), at(order.requestedAt)],
  ];
  if (order.plan) {
    rows.push([t("portal.workOrders.planned"), `${at(order.plan.start)} – ${at(order.plan.end)}`]);
    rows.push([t("portal.workOrders.mechanics"), order.plan.mechanics.map((subject) => names.get(subject) ?? subject).join(", ")]);
  }

  if (order.reason) {
    rows.push([t("portal.workOrders.reason"), order.reason]);
  }

  return (
    <dl className="grid gap-x-6 gap-y-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4 md:grid-cols-2">
      {rows.map(([label, value]) => (
        <div key={label} className="flex flex-col gap-0.5">
          <dt className="text-sm text-text-muted">{label}</dt>
          <dd className="font-medium">{value}</dd>
        </div>
      ))}
    </dl>
  );
}

function Checklist({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  if (order.tasks.length === 0) {
    return null;
  }

  return (
    <section aria-label={t("portal.workOrders.tasks")} className="flex flex-col gap-2">
      <h2 className="text-lg font-semibold">{t("portal.workOrders.tasks")}</h2>
      <ul className="flex flex-col gap-1">
        {order.tasks.map((task, at) => (
          <li key={`${String(at)}-${task.title}`} className="flex items-center gap-2">
            {task.done ? <CheckSquare aria-hidden className="size-4 text-success" /> : <Square aria-hidden className="size-4 text-text-muted" />}
            <span>{task.title}</span>
            <span className="sr-only">{t(task.done ? "portal.workOrders.done" : "portal.workOrders.notDone")}</span>
          </li>
        ))}
      </ul>
    </section>
  );
}
