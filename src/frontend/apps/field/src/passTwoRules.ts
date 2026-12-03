import type { CustomerRow, OpenTruckRecord, TruckRow } from "@karry/offline";
import type { Photo } from "./camera";
import { maxWeighKg, weighedKg } from "./passOneRules";

/**
 * The second pass at the desk (ADR-0044 §1-§2, ADR-0045 §8): the same net, refusals and flags as the server's
 * `TicketRules`, and the desk's own warnings before signing. Both sides read `tests/vectors/scale-ticket-rules.json`
 * in their tests, so the desk never blocks what the server accepts unflagged, nor signs what it refuses.
 */

/** How a weight was read: typed from the indicator (with its photo), or the truck's registered tare. */
export type WeightSource = "manual" | "stored_tare";

export interface PassWeight {
  /** Whole kg. */
  kg: number;
  source: WeightSource;
}

/** What the server will check at issue, as the desk knows it offline. */
export interface TicketCheckInput {
  direction: OpenTruckRecord["direction"];
  first: PassWeight;
  second: PassWeight;
  storedTareAllowed: boolean;
  customerBlocked: boolean;
  /** A site manager's override of a blocked customer (RULE-WB-07): who and why. */
  override: { by: string; reason: string } | null;
}

/** The server's refusals the desk checks before signing (its error codes). */
export type TicketError =
  | "weighbridge.weight_invalid" | "weighbridge.net_negative" | "weighbridge.stored_tare_not_allowed" | "weighbridge.stored_tare_position"
  | "weighbridge.customer_blocked";

export interface TicketCheck {
  /** Net in kg, null when the weights are refused. */
  net: number | null;
  error: TicketError | null;
  /** `STORED_TARE`, `RULE-WB-07`: what the ticket will carry for review. */
  flags: string[];
}

/** An override's reason is 1 to 200 characters, as the server's `TicketRules.ReasonMaxLength`. */
export const overrideReasonMaxLength = 200;

/** How far the empty weighing may stray from the registered tare before the desk warns, in % (RULE-WB-01's default). */
export const tareDeviationPercent = 3;

/** What the desk warns about before signing; a warning never stops the ticket. */
export type DeskWarning = "over_payload" | "tare_deviation" | "over_order";

const isWeight = (kg: number) => Number.isInteger(kg) && kg > 0 && kg <= maxWeighKg;

/** The empty weighing: the first pass when the truck leaves (a sale), the second when it comes in (a supply). */
function tareOf(input: Pick<TicketCheckInput, "direction" | "first" | "second">): { tare: PassWeight; loaded: PassWeight } {
  return input.direction === "outbound" ? { tare: input.first, loaded: input.second } : { tare: input.second, loaded: input.first };
}

function weightError(input: TicketCheckInput): TicketError | null {
  if (!isWeight(input.first.kg) || !isWeight(input.second.kg)) {
    return "weighbridge.weight_invalid";
  }

  const { tare, loaded } = tareOf(input);
  if (loaded.source === "stored_tare") {
    return "weighbridge.stored_tare_position";
  }

  return tare.source === "stored_tare" && !input.storedTareAllowed ? "weighbridge.stored_tare_not_allowed" : null;
}

/** A reason of 1 to 200 characters once trimmed. */
const isReason = (reason: string) => reason.length > 0 && reason.length <= overrideReasonMaxLength;

/** An override names who gave it and why. */
function overrideGiven(override: TicketCheckInput["override"]): boolean {
  if (override === null) {
    return false;
  }

  return override.by.trim() !== "" && isReason(override.reason.trim());
}

/** The net, the server's refusal if any, and the flags, as the server's `TicketRules` gives them. */
export function checkTicket(input: TicketCheckInput): TicketCheck {
  const flags = [
    ...(tareOf(input).tare.source === "stored_tare" ? ["STORED_TARE"] : []),
    ...(input.customerBlocked ? ["RULE-WB-07"] : []),
  ];
  const refused = weightError(input);
  if (refused) {
    return { net: null, error: refused, flags };
  }

  const net = input.direction === "outbound" ? input.second.kg - input.first.kg : input.first.kg - input.second.kg;
  if (net < 0) {
    return { net: null, error: "weighbridge.net_negative", flags };
  }

  return { net, error: input.customerBlocked && !overrideGiven(input.override) ? "weighbridge.customer_blocked" : null, flags };
}

/**
 * What the desk warns about before signing (never a refusal): a net above the truck's legal payload, and an empty
 * weighing more than 3 % from its registered tare (a different trailer, or a wrong reading). None for refused weights.
 */
export function deskWarnings(input: Pick<TicketCheckInput, "direction" | "first" | "second">, net: number | null, truck: { tareKg: string | null; maxPayloadKg: string | null }): DeskWarning[] {
  // Weights the server refuses get their refusal, not warnings about them.
  if (net === null) {
    return [];
  }

  const warnings: DeskWarning[] = [];
  if (truck.maxPayloadKg !== null && net > Number(truck.maxPayloadKg)) {
    warnings.push("over_payload");
  }

  const { tare } = tareOf(input);
  if (tare.source === "manual" && truck.tareKg !== null) {
    const registered = Number(truck.tareKg);
    // In whole kg, no fraction: |weighed − registered| × 100 > registered × 3, so 3 % exactly is not warned.
    if (Math.abs(tare.kg - registered) * 100 > registered * tareDeviationPercent) {
      warnings.push("tare_deviation");
    }
  }

  return warnings;
}

/** The second pass as typed: the weight, its photo, and a site manager's override of a blocked customer. */
export interface PassTwoInput {
  weight: string;
  photo: Photo | null;
  overrideBy: string;
  overrideReason: string;
}

/** What the second pass gives: the check as the server will make it, the desk's warnings, and whether it may be signed. */
export interface PassTwoResult {
  check: TicketCheck;
  warnings: ReturnType<typeof deskWarnings>;
  /** A weight, its photo and no refusal: the ticket can be signed (slice 6). */
  ready: boolean;
}

/** A site manager's override as typed, null when neither who nor why is given. */
export function overrideOf(input: Pick<PassTwoInput, "overrideBy" | "overrideReason">): { by: string; reason: string } | null {
  return input.overrideBy.trim() === "" && input.overrideReason.trim() === "" ? null : { by: input.overrideBy, reason: input.overrideReason };
}

/** The result of the second pass for an open truck, recomputed on every keystroke. */
export function passTwoResult(open: OpenTruckRecord, truck: TruckRow, customer: CustomerRow | null, input: PassTwoInput): PassTwoResult | null {
  const kg = weighedKg(input.weight);
  if (kg === null) {
    return null;
  }

  const weighing = { direction: open.direction, first: { kg: Number(open.firstPass.kg), source: "manual" as const }, second: { kg: Number(kg), source: "manual" as const } };
  const check = checkTicket({
    ...weighing, storedTareAllowed: false, customerBlocked: customer?.blocked ?? false,
    override: overrideOf(input),
  });
  return { check, warnings: deskWarnings(weighing, check.net, truck), ready: check.error === null && input.photo !== null };
}
