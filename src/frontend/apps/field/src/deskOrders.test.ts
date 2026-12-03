// @vitest-environment node
import "fake-indexeddb/auto";
import { openOfflineDb, type DeskTicketRecord, type OrderRow } from "@karry/offline";
import { orderAtDesk, takesPastLimit, withOrder } from "./deskOrders";
import { changePassOne, type PassOneInput } from "./passOneRules";

const order = (overrides: Partial<OrderRow> = {}): OrderRow => ({
  id: "or1", customerId: "c1", productId: "p1", reference: "BC-118", quantity: 30, unit: "t", deliverFrom: "2026-12-01", deliverTo: "2026-12-31",
  delivered: "10", limit: "33", ...overrides,
});

const input: PassOneInput = { direction: "outbound", customerId: null, productId: null, weight: "", photo: null, driver: "" };

describe("an order on the first pass (P3.6 slice 8)", () => {
  it("takes the chosen order's customer and product, and drops it when either is changed away", () => {
    const orders = [order()];

    const chosen = changePassOne({ ...input, customerId: "c1" }, { orderId: "or1" }, orders);
    expect(chosen).toMatchObject({ orderId: "or1", customerId: "c1", productId: "p1" });
    expect(changePassOne(chosen, { weight: "14250" }, orders).orderId).toBe("or1");
    expect(changePassOne(chosen, { productId: "p2" }, orders).orderId).toBeNull();
    expect(changePassOne(chosen, { customerId: "c2" }, orders).orderId).toBeNull();
    expect(changePassOne(chosen, { orderId: null }, orders)).toMatchObject({ orderId: null, productId: "p1" });
  });
});

describe("an order's tolerance at the desk (TC-P3-SAL-005)", () => {
  it("warns past the limit only, compared in grams, and never for an order in loose m³", () => {
    const progress = { order: order(), delivered: 10 };

    expect(takesPastLimit(progress, 23_000)).toBe(false);
    expect(takesPastLimit(progress, 23_001)).toBe(true);
    expect(takesPastLimit({ order: order({ limit: "0.3" }), delivered: 0.1 }, 200)).toBe(false);
    expect(takesPastLimit({ order: order({ unit: "m3-loose" }), delivered: 10 }, 90_000)).toBe(false);
    expect(takesPastLimit(progress, null)).toBe(false);
  });

  it("adds the warning and the flag the server will give, and leaves a ticket within the order as it is", () => {
    const result = { check: { net: 24_000, error: null, flags: ["STORED_TARE"] }, warnings: [], ready: true };
    const progress = { order: order(), delivered: 10 };

    expect(withOrder(result, progress)).toEqual({ ...result, warnings: ["over_order"], check: { ...result.check, flags: ["STORED_TARE", "ORDER_OVER_TOLERANCE"] } });
    expect(withOrder({ ...result, check: { ...result.check, net: 20_000 } }, progress)?.warnings).toEqual([]);
    expect(withOrder(result, null)).toBe(result);
  });

  it("counts the desk's tickets the server has not confirmed yet, not those it did", async () => {
    const db = openOfflineDb(`orders-${crypto.randomUUID()}`);
    await db.orders.put(order());
    const ticket = (id: string, netKg: number): DeskTicketRecord => ({
      id, commandId: `cmd-${id}`, number: { number: 1 }, plate: "123 TU 4567", direction: "outbound", product: "G", customer: null, driver: null,
      first: { kg: "0", at: "" }, second: { kg: "0", at: "" }, netKg, weighmaster: "W", price: null, flags: [], signedAt: `2026-12-03T0${id}:00:00Z`, orderId: "or1",
    });
    await db.deskTickets.bulkPut([ticket("1", 4000), ticket("2", 6000), ticket("3", 9000)]);
    const command = (id: string, status: "pending" | "confirmed") => ({ commandId: `cmd-${id}`, sequence: Number(id), status }) as never;
    await db.outbox.bulkPut([command("1", "pending"), command("2", "confirmed")]);

    expect(await orderAtDesk(db, "or1")).toEqual({ order: order(), delivered: 10 + 4 + 9 });
    expect(await orderAtDesk(db, "gone")).toBeNull();
    await db.delete();
  });
});
