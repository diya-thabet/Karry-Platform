import { endFlags, flags, instantTicks, meterTenths, meterText, type MeterKind } from "./shiftRules";

/**
 * Why an end cannot be signed, as the end screen explains it (US-P2-FO-04 AC2): `value` not a meter value; `below`
 * the meter went backwards (Δ negative); `tooLong` an hour meter ran more than the real time plus 30 minutes;
 * `beforeStart` the end is not after the start. A meter event will allow the first two (P2.7).
 */
export type EndBlock = "value" | "below" | "tooLong" | "beforeStart";

export interface EndAssessment {
  block: EndBlock | null;
  /** Δ in tenths when the value reads, else null. */
  deltaTenths: number | null;
}

/**
 * The end of an entry on a failed meter (US-P2-AST-02): its start plus the operating time (hours) or distance (km) the
 * operator gives, as a meter value; null when the amount is not a number with at most one decimal. The signed record
 * keeps its shape (a start and an end value); the server marks the entry estimated because the meter was failed.
 */
export function estimatedEndValue(startValue: string, amount: string): string | null {
  const start = meterTenths(startValue);
  const run = meterTenths(amount);
  return start === null || run === null ? null : meterText(start + run);
}

/** The end and start readings and the start time, or null when one of them does not read. */
function readings(input: { value: string; startedAt: string; startValue: string }) {
  const endTenths = meterTenths(input.value);
  const startTenths = meterTenths(input.startValue);
  if (endTenths === null || startTenths === null) {
    return null;
  }

  const startedAt = instantTicks(input.startedAt);
  return startedAt === null ? null : { endTenths, startTenths, startedAt };
}

/** The checks of the end screen, with the rules the server applies (shared vectors, `shiftRules.ts`). */
export function assessEnd(input: { value: string; meterKind: string; startedAt: string; startValue: string; endedAt: Date }): EndAssessment {
  const read = readings(input);
  if (!read) {
    return { block: "value", deltaTenths: null };
  }

  const segment = { ...read, endedAt: BigInt(input.endedAt.getTime()) * 10_000n };
  const raised = endFlags(input.meterKind as MeterKind, segment);
  const deltaTenths = segment.endTenths - segment.startTenths;
  if (raised.includes(flags.endBeforeStart)) {
    return { block: "beforeStart", deltaTenths };
  }

  if (raised.includes(flags.delta)) {
    return { block: deltaTenths < 0 ? "below" : "tooLong", deltaTenths };
  }

  return { block: null, deltaTenths };
}
