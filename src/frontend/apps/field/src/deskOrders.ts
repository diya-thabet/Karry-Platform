import type { KarryOfflineDb, OrderRow } from "@karry/offline";
import type { PassTwoResult } from "./passTwoRules";

/** An open order as the desk knows it now: the server's row, and what it delivered with this desk's tickets not yet counted. */
export interface OrderAtDesk { order: OrderRow; delivered: number }

/** The flag the server gives a ticket that takes its order past the tolerance (ADR-0051 §5). */
export const orderOverTolerance = "ORDER_OVER_TOLERANCE";

/**
 * The order and its progress at the desk: what the server counted at the last pull, plus the net of this desk's tickets
 * for it that the server has not confirmed yet (offline, or in the outbox). Only an order in tonnes adds them: the desk
 * holds no density to turn a mass into loose m³. Null when the order is no longer open here.
 */
export async function orderAtDesk(db: KarryOfflineDb, orderId: string): Promise<OrderAtDesk | null> {
  const order = await db.orders.get(orderId);
  if (!order) {
    return null;
  }

  const tickets = await db.deskTickets.where("orderId").equals(orderId).toArray();
  const commands = await db.outbox.bulkGet(tickets.map((t) => t.commandId));
  const uncountedKg = tickets.filter((_, i) => commands[i]?.status !== "confirmed" && commands[i]?.status !== "rejected").reduce((kg, t) => kg + t.netKg, 0);
  return { order, delivered: Number(order.delivered) + (order.unit === "t" ? uncountedKg / 1000 : 0) };
}

const grams = (tonnes: number) => Math.round(tonnes * 1_000_000);

/**
 * Whether a net of `netKg` takes the order past its limit (TC-P3-SAL-005), compared in whole grams so that exactly at
 * the limit is not past it, as on the server. Only for an order in tonnes: an order in loose m³ is flagged by the server,
 * which knows the density in force.
 */
export function takesPastLimit(progress: OrderAtDesk, netKg: number | null): boolean {
  if (netKg === null || progress.order.unit !== "t") {
    return false;
  }

  return grams(progress.delivered) + netKg * 1000 > grams(Number(progress.order.limit));
}

/**
 * The second pass's result with its order's warning (ADR-0051 §5): a ticket taking the order past its tolerance is
 * warned and shows the flag it will carry, and is never refused.
 */
export function withOrder(result: PassTwoResult | null, progress: OrderAtDesk | null): PassTwoResult | null {
  if (!result || !progress) {
    return result;
  }

  return takesPastLimit(progress, result.check.net)
    ? { ...result, warnings: [...result.warnings, "over_order"], check: { ...result.check, flags: [...result.check.flags, orderOverTolerance] } }
    : result;
}
