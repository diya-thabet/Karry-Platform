import { useTranslation } from "@karry/i18n";
import { StatusChip, type Status } from "@karry/ui";
import type { WorkOrder } from "./workOrders";

const tones: Record<string, Status> = {
  requested: "pending",
  approved: "pending",
  scheduled: "pending",
  in_progress: "warning",
  completed: "warning",
  verified: "ok",
  closed: "ok",
  cancelled: "error",
};

/** The state of a work order, in words and with its icon. */
export function WorkOrderStatusChip({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  return <StatusChip status={tones[order.status] ?? "pending"}>{t(`portal.workOrders.status.${order.status}`)}</StatusChip>;
}

/** An urgent or high priority is marked; a normal one is not worth a mark. */
export function PriorityChip({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  if (order.priority === "low" || order.priority === "normal") {
    return <span className="text-sm text-text-muted">{t(`portal.workOrders.priority.${order.priority}`)}</span>;
  }

  return <StatusChip status={order.priority === "urgent" ? "error" : "warning"}>{t(`portal.workOrders.priority.${order.priority}`)}</StatusChip>;
}
