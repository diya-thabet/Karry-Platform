import type { Bin, IssueCorrection, SignedLine, StockRow } from "./api";
import { serialsOf } from "./receiveDraft";

/** Where the parts of a line came from: as typed, the serial numbers one to a line. */
export interface Source {
  binId: string;
  lot: string;
  serials: string;
}

export const signedSource = (line: Pick<SignedLine, "binId" | "lot" | "serials">): Source =>
  ({ binId: line.binId ?? "", lot: line.lot ?? "", serials: (line.serials ?? []).join("\n") });

/** The lot, serial numbers and bin of a line, in brackets; nothing when it has none. */
export function sourceText(line: Pick<SignedLine, "binId" | "lot" | "serials">, bins: readonly Bin[]): string {
  const bin = bins.find((one) => one.id === line.binId)?.code;
  const parts = [line.lot, ...(line.serials ?? []), bin].filter(Boolean);
  return parts.length > 0 ? `(${parts.join(", ")})` : "";
}

/** The whole of where a line came from: the server replaces the bin, the lot and the serial numbers together. */
function correctionOf(line: number, source: Source): IssueCorrection {
  const serials = serialsOf(source.serials);
  return { line, binId: source.binId || null, lot: source.lot || null, serials: serials.length > 0 ? serials : null };
}

/** What was found to be different from what was signed; nothing for a line that is as it was. */
export function correctionsOf(lines: readonly SignedLine[], found: Readonly<Record<number, Source>>): IssueCorrection[] {
  return lines.flatMap((line, at) => {
    const source = found[at];
    const right = source && correctionOf(at, source);
    return right && JSON.stringify(right) !== JSON.stringify(correctionOf(at, signedSource(line))) ? [right] : [];
  });
}

export interface Choice {
  value: string;
  label: string;
}

/** The lots the store holds, and the one signed for even when it holds none: that is often why the issue waits. */
export function lotChoices(row: StockRow | undefined, signed: string): Choice[] {
  const held = (row?.lots ?? []).filter((one) => Number(one.quantity) > 0 || one.lot === signed).map((one) => ({ value: one.lot, label: `${one.lot} (${String(one.quantity)})` }));
  return signed === "" || held.some((one) => one.value === signed) ? held : [...held, { value: signed, label: `${signed} (0)` }];
}

/** The bins in use, and the one signed for, each with how many of the item (of this lot) it holds. */
export function binChoices(bins: readonly Bin[], row: StockRow | undefined, { lot, signed }: { lot: string; signed: string }): Choice[] {
  const placed = (row?.placed ?? []).filter((one) => lot === "" || one.lot === lot);
  const held = (code: string) => placed.filter((one) => one.bin === code).reduce((sum, one) => sum + Math.round(Number(one.quantity) * 1000), 0) / 1000;
  return bins.filter((bin) => bin.status === "active" || bin.id === signed).map((bin) => ({ value: bin.id, label: `${bin.code} (${String(held(bin.code))})` }));
}
