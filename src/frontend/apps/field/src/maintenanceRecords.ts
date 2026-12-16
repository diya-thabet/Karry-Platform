import { photoReference } from "./camera";
import { decimalUnits, type Built } from "./fuelRecords";

/** The record types the server's strict readers take (Maintenance `BreakdownRecord`, `FieldReportRecord`), version 1. */
export const breakdownRecordType = "maintenance.breakdown";
export const fieldReportRecordType = "maintenance.field_report";

/** The commands that carry them. */
export const breakdownCommand = "maintenance.breakdown.report.v1";
export const fieldReportCommand = "maintenance.field_report.v1";

/** The limits of the server's readers, as they are (a record outside them is refused for good, and a signed fact is lost). */
export const limits = { maxDescription: 1000, maxHours: 24, maxLines: 50 } as const;

const instant = (at: Date) => at.toISOString();

/** What is typed for a breakdown: the machine, what is wrong, whether it stopped, when it was seen, the photo. */
export interface BreakdownForm {
  breakdownId: string; assetId: string; description: string; machineStopped: boolean; at: Date; photoSha256: string;
}

export interface BreakdownRecord {
  breakdownId: string; assetId: string; description: string; machineStopped: boolean; reportedAt: string; photo: string;
}

export function breakdownRecord(form: BreakdownForm): Built<BreakdownRecord> {
  const description = form.description.trim();
  return description === "" || description.length > limits.maxDescription
    ? { refused: "description" }
    : {
      record: {
        breakdownId: form.breakdownId, assetId: form.assetId, description, machineStopped: form.machineStopped,
        reportedAt: instant(form.at), photo: photoReference(form.photoSha256),
      },
    };
}

/** A part typed as "Oil filter x2" (one a line): the name and the quantity, one when none is typed. */
export function partLine(line: string): { name: string; quantity: number } | undefined {
  const typed = /^(.*?)\s*[x×]\s*(\d+(?:[.,]\d+)?)$/iu.exec(line.trim());
  const name = (typed?.[1] ?? line).trim();
  const units = typed?.[2] === undefined ? 100n : decimalUnits(typed[2], 2);
  return name === "" || units === undefined || units <= 0n ? undefined : { name, quantity: Number(units) / 100 };
}

/** What a mechanic typed for the work since the last report. */
export interface FieldReportForm {
  reportId: string; workOrderId: string; at: Date; doneTasks: readonly number[]; hours: string; parts: string; complete: boolean; photoAfterSha256: string | null;
}

export interface FieldReportRecord {
  reportId: string; workOrderId: string; at: string; doneTasks: number[];
  labour: { start: string; end: string }[]; parts: { name: string; quantity: number }[];
  meters: never[]; photos: { kind: "before" | "after"; photo: string }[]; complete: boolean;
}

/** Hours typed ("2", "1,5") as a stretch of work that ends now; none typed is no labour. */
function labourOf(hours: string, at: Date): { start: string; end: string }[] | undefined {
  if (hours.trim() === "") {
    return [];
  }

  const units = decimalUnits(hours, 2);
  const typed = units === undefined ? undefined : Number(units) / 100;
  return typed !== undefined && typed > 0 && typed <= limits.maxHours ? [{ start: instant(new Date(at.getTime() - typed * 3_600_000)), end: instant(at) }] : undefined;
}

export function fieldReportRecord(form: FieldReportForm): Built<FieldReportRecord> {
  const labour = labourOf(form.hours, form.at);
  const typed = form.parts.split("\n").map((line) => line.trim()).filter((line) => line !== "").map(partLine);
  if (labour === undefined) {
    return { refused: "hours" };
  }

  if (typed.length > limits.maxLines || typed.some((part) => part === undefined)) {
    return { refused: "parts" };
  }

  return {
    record: {
      reportId: form.reportId, workOrderId: form.workOrderId, at: instant(form.at), doneTasks: [...form.doneTasks].sort((a, b) => a - b), labour,
      parts: typed.filter((part) => part !== undefined), meters: [],
      photos: form.photoAfterSha256 === null ? [] : [{ kind: "after", photo: photoReference(form.photoAfterSha256) }], complete: form.complete,
    },
  };
}
