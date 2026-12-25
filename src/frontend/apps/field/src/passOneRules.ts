import { uuidv7, type KarryOfflineDb, type OpenTruckRecord, type OrderRow, type TicketCorrection, type TruckRow } from "@karry/offline";
import type { Photo } from "./camera";

/** `outbound`: a sale, the truck comes in empty; `inbound`: a supply, it comes in full (ADR-0044 §1). */
export type Direction = OpenTruckRecord["direction"];

/** The heaviest weight a desk takes, in kg: above any legal road vehicle, so a typo of one digit too many is caught. */
export const maxWeighKg = 100_000;

/** What the weighmaster entered for the first pass. */
export interface PassOneInput {
  direction: Direction;
  customerId: string | null;
  productId: string | null;
  /** As typed: whole kilograms, spaces allowed between thousands ("14 250"). */
  weight: string;
  photo: Photo | null;
  driver: string;
  /** The original ticket and its effective reversal, when this weighing corrects one (P3.6 slice 5). */
  corrects?: TicketCorrection;
  /** The customer's open sales order the truck loads for (P3.6 slice 8, ADR-0051 §5), if any. */
  orderId?: string | null;
}

/**
 * The first pass after a change, with its order kept consistent (ADR-0051 §5: the server refuses an order of another
 * customer or product): choosing an order takes its customer and product; changing the customer or the product away
 * from the order's drops the order.
 */
export function changePassOne(input: PassOneInput, values: Partial<PassOneInput>, orders: readonly OrderRow[]): PassOneInput {
  const next = { ...input, ...values };
  const order = orders.find((o) => o.id === next.orderId);
  if (!order) {
    return { ...next, orderId: null };
  }

  if ("orderId" in values) {
    return { ...next, customerId: order.customerId, productId: order.productId };
  }

  return order.customerId === next.customerId && order.productId === next.productId ? next : { ...next, orderId: null };
}

/** Why the first pass cannot be kept yet, in the order of the form. */
export type PassOneProblem = "product" | "weight" | "photo";

/**
 * The weight typed for a pass as a decimal string of whole kilograms, or null when it is not one: digits only (spaces
 * between groups allowed), more than 0 and at most {@link maxWeighKg}. A comma or a point is refused, since "14,250"
 * could be either 14 250 kg or 14.25 kg: the indicator shows whole kilograms.
 */
export function weighedKg(text: string): string | null {
  const digits = text.trim().replace(/\s/g, "");
  if (!/^\d{1,6}$/.test(digits)) {
    return null;
  }

  const kg = Number(digits);
  return kg > 0 && kg <= maxWeighKg ? String(kg) : null;
}

/** What is missing or wrong before the first pass can be kept (a manual weight needs its indicator photo, RULE-WB-05). */
export function passOneProblems(input: PassOneInput): PassOneProblem[] {
  const problems: PassOneProblem[] = [];
  if (input.productId === null) {
    problems.push("product");
  }

  if (weighedKg(input.weight) === null) {
    problems.push("weight");
  }

  if (input.photo === null) {
    problems.push("photo");
  }

  return problems;
}

/** What the weighing is for, when it is for something: a ticket it corrects, an order it loads for. */
const reasonsOf = ({ corrects, orderId }: PassOneInput) => ({ ...(corrects ? { corrects } : {}), ...(orderId ? { orderId } : {}) });

/**
 * Keeps the first pass on the desk (ADR-0045 §6): the truck is now open, waiting for its second pass. Refused (null)
 * while a problem remains or while the truck is already open, so one truck is never on the scale twice.
 */
export async function keepPassOne(db: KarryOfflineDb, truck: TruckRow, input: PassOneInput, who: { userId: string; at: Date; firstPassMs?: number }): Promise<OpenTruckRecord | null> {
  // What passOneProblems checks, one by one: the weight, the product, the photo.
  const kg = weighedKg(input.weight);
  const { productId, photo } = input;
  if (kg === null || productId === null) {
    return null;
  }

  if (photo === null) {
    return null;
  }

  const driver = input.driver.trim();
  const open: OpenTruckRecord = {
    id: uuidv7(), truckId: truck.id, plate: truck.plate, direction: input.direction, customerId: input.customerId, productId,
    driver: driver === "" ? null : driver, firstPass: { kg, at: who.at.toISOString(), photo }, weighmasterId: who.userId,
    ...(who.firstPassMs === undefined ? {} : { firstPassMs: who.firstPassMs }),
    ...reasonsOf(input),
  };
  return db.transaction("rw", db.openTrucks, async () => {
    if (await db.openTrucks.where("truckId").equals(truck.id).count() > 0) {
      return null;
    }

    await db.openTrucks.add(open);
    return open;
  });
}

/** The trucks waiting for their second pass, the oldest first. */
export async function openTrucks(db: KarryOfflineDb): Promise<OpenTruckRecord[]> {
  return (await db.openTrucks.toArray()).sort((a, b) => a.firstPass.at.localeCompare(b.firstPass.at));
}
