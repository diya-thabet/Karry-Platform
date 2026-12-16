import type { WorkOrder } from "./workOrders";

/** The work orders not yet finished, by how long ago they were asked for. */
export function backlogByAge(orders: readonly Pick<WorkOrder, "status" | "requestedAt">[], now: Date) {
  const open = orders.filter((order) => ["requested", "approved", "scheduled", "in_progress"].includes(order.status));
  const days = (order: (typeof open)[number]) => (now.getTime() - new Date(order.requestedAt).getTime()) / 86_400_000;
  return {
    week: open.filter((order) => days(order) <= 7).length,
    month: open.filter((order) => days(order) > 7 && days(order) <= 30).length,
    older: open.filter((order) => days(order) > 30).length,
  };
}
