import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import type { useTranslation } from "@karry/i18n";
import type { Status } from "@karry/ui";
import { useAccess, useApi } from "../app/api";

export type IntegrityRule = components["schemas"]["RuleResponse"];
export type RuleThreshold = components["schemas"]["ThresholdResponse"];
export type IntegrityFlag = components["schemas"]["IntegrityFlagResponse"];
type TFunction = ReturnType<typeof useTranslation>["t"];

export const FlagsReadPermission = "integrity.flags.read";
export const RulesManagePermission = "integrity.rules.manage";
export const FlagsSettlePermission = "integrity.flags.settle";

/**
 * Why a continuity gap is settled (US-P2-FO-08 AC1, ADR-0037 §7), as the API names them. A data-entry error is not
 * among them: the entry is corrected in Review and the gap closes by itself.
 */
export const settlementReasons = ["meter_replaced", "meter_reset", "maintenance_run", "towing", "unexplained"] as const;

/** What happened, as the API takes it: 1 to 500 characters. */
export function settlementCommentOk(text: string): boolean {
  const length = text.trim().length;
  return length >= 1 && length <= 500;
}

export const rulesKey = ["integrity", "rules"] as const;
export const flagsKey = ["integrity", "flags"] as const;

/** Severity as a chip: never colour alone, the chip carries the word too. */
export const severityStatus: Record<string, Status> = { low: "pending", medium: "warning", high: "error", critical: "error" };

/** Every rule as the company runs it (ADR-0036 §1). Nothing is asked without the permission. */
export function useIntegrityRules() {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: rulesKey,
    queryFn: async () => (await api.GET("/api/v1/integrity/rules")).data?.items ?? [],
    enabled: can(FlagsReadPermission),
  });
}

/**
 * A typed threshold as the API takes it ("0,5" → "0.5"), kept as text so no precision is lost; null when it is not a
 * plain number within the threshold's range with at most its decimals (the server checks it again).
 */
export function thresholdText(text: string, threshold: RuleThreshold): string | null {
  const value = text.trim().replace(",", ".");
  const decimals = Number(threshold.decimals);
  const pattern = decimals > 0 ? new RegExp(`^\\d+(\\.\\d{1,${String(decimals)}})?$`) : /^\d+$/;
  if (!pattern.test(value)) {
    return null;
  }

  const number = Number(value);
  return number >= Number(threshold.min) && number <= Number(threshold.max) ? value : null;
}

/** Why a flag closed, in words: no longer found by a new check, or settled by a person with a reason (ADR-0037 §7). */
export function closeReason(t: TFunction, reason: string): string {
  if (reason === "re-evaluated") {
    return t("portal.integrity.flags.reevaluated");
  }

  if (reason.startsWith("case:")) {
    return t("portal.integrity.flags.caseResolved", { resolution: reason.slice("case:".length) });
  }

  return reason.startsWith("settled:") ? t("portal.integrity.flags.settled", { reason: reason.slice("settled:".length) }) : reason;
}

/** The values each rule's explanation names (the details the server keeps on the flag, ADR-0036 §2). */
const explained: Record<string, readonly string[]> = {
  "RULE-FO-01": ["meterKind", "expectedValue", "foundValue", "difference"],
  "RULE-FO-02": ["meterKind", "startValue", "endValue", "delta", "minutes", "toleranceHours"],
  "RULE-FO-03": ["part", "minutesAhead"],
  "RULE-FO-04": ["part", "metresOutside", "accuracyMetres", "marginMetres"],
  "RULE-FO-05": ["part"],
  "RULE-FO-06": ["part", "otherEntries"],
  "RULE-FO-07": ["type"],
  "RULE-FO-08": ["shiftEndsAt", "graceMinutes"],
  "RULE-FO-09": ["part", "reason"],
  "RULE-FO-10": ["validMinutes"],
  "RULE-FO-11": ["cause"],
  "RULE-WB-01": ["plate", "measured", "registered", "percent", "tolerance"],
  "RULE-WB-02": ["plate", "net", "payload"],
  "RULE-WB-03": ["minutes", "minimum"],
  "RULE-WB-04": ["at", "margin"],
  "RULE-WB-05": ["part"],
  "RULE-WB-06": ["name", "reversed", "tickets", "median", "days"],
  "RULE-WB-07": ["by", "reason"],
  "RULE-FUEL-01": ["delivered", "measured", "percent", "tolerance"],
  "RULE-FUEL-02": ["litres", "tank", "margin"],
  "RULE-FUEL-03": ["reading", "expected", "tolerance"],
  "RULE-FUEL-04": ["storage", "day", "variance", "percent", "tolerance", "uncertainty"],
  "RULE-FUEL-05": ["asset", "meterKind", "rate", "expected", "percent", "source", "samples"],
  "RULE-FUEL-06": ["current", "previous", "used", "minimum"],
  "RULE-FUEL-07": ["at", "margin"],
  "RULE-FUEL-08": ["count", "small", "hours"],
};

/** The fuel rules (US-P3-FUEL-02 to 04): each text takes the finding's own figures. */
function fuelExplanation(t: TFunction, rule: string, d: IntegrityFlag["details"]): string {
  const n = (key: string) => Number(d[key]);
  switch (rule) {
    case "RULE-FUEL-01":
      return t("portal.integrity.flag.RULE-FUEL-01", { delivered: n("delivered"), measured: n("measured"), percent: n("percent"), tolerance: n("tolerance") });
    case "RULE-FUEL-02":
      return t("portal.integrity.flag.RULE-FUEL-02", { litres: n("litres"), tank: n("tank"), margin: n("margin") });
    case "RULE-FUEL-03":
      return t("portal.integrity.flag.RULE-FUEL-03", { reading: n("reading"), expected: n("expected"), tolerance: n("tolerance") });
    case "RULE-FUEL-04":
      // A site day: noon keeps the same date in every time zone the portal is read in.
      return t("portal.integrity.flag.RULE-FUEL-04", {
        storage: d.storage ?? "", day: new Date(`${d.day ?? ""}T12:00:00`), variance: n("variance"), percent: n("percent"), tolerance: n("tolerance"), uncertainty: n("uncertainty"),
      });
    case "RULE-FUEL-05": {
      const burnt = t("portal.integrity.flag.RULE-FUEL-05", {
        asset: d.asset ?? "", unit: d.meterKind === "hours" ? "h" : "km", rate: n("rate"), expected: n("expected"), percent: n("percent"), source: d.source ?? "", samples: n("samples"),
      });
      return d.estimated === "yes" ? `${burnt} ${t("portal.integrity.flag.RULE-FUEL-05.estimated")}` : burnt;
    }
    case "RULE-FUEL-06":
      return t("portal.integrity.flag.RULE-FUEL-06", { current: n("current"), previous: n("previous"), used: n("used"), minimum: n("minimum") });
    case "RULE-FUEL-07":
      return t("portal.integrity.flag.RULE-FUEL-07", { at: new Date(d.at ?? 0), margin: n("margin") });
    default:
      return t("portal.integrity.flag.RULE-FUEL-08", { count: n("count"), small: n("small"), hours: n("hours") });
  }
}

/**
 * What a flag found, in words, with the values it was raised on (US-P2-INT-01 AC2); a flag without them (an older
 * rule version, an unknown rule) falls back to what the rule checks.
 */
export function flagExplanation(t: TFunction, flag: IntegrityFlag): string {
  const d = flag.details;
  const needed = explained[flag.rule];
  if (!needed || needed.some((key) => d[key] === undefined)) {
    return t(`portal.integrity.rule.${flag.rule}.description`, { defaultValue: flag.rule });
  }

  return (flag.rule.startsWith("RULE-FUEL-") ? fuelExplanation : fieldExplanation)(t, flag.rule, d);
}

/** The field and weighbridge rules: each text takes the finding's own figures. */
function fieldExplanation(t: TFunction, rule: string, d: IntegrityFlag["details"]): string {
  const n = (key: string) => Number(d[key]);
  const unit = d.meterKind === "hours" ? "h" : "km";
  const part = d.part === "start" ? "start" : "end";
  switch (rule) {
    case "RULE-FO-01":
      return t("portal.integrity.flag.RULE-FO-01", { found: n("foundValue"), expected: n("expectedValue"), difference: n("difference"), unit });
    case "RULE-FO-02":
      return t("portal.integrity.flag.RULE-FO-02", {
        start: n("startValue"), end: n("endValue"), delta: n("delta"), minutes: n("minutes"), tolerance: n("toleranceHours"), unit,
      });
    case "RULE-FO-03":
      return t("portal.integrity.flag.RULE-FO-03", { part, minutes: Math.abs(n("minutesAhead")), direction: n("minutesAhead") < 0 ? "behind" : "ahead" });
    case "RULE-FO-04":
      return t("portal.integrity.flag.RULE-FO-04", { part, outside: n("metresOutside"), accuracy: n("accuracyMetres"), margin: n("marginMetres") });
    case "RULE-FO-05":
      return t("portal.integrity.flag.RULE-FO-05", { part });
    case "RULE-FO-06":
      return d.sameAsStart === "true"
        ? t("portal.integrity.flag.RULE-FO-06.sameAsStart")
        : t("portal.integrity.flag.RULE-FO-06", { part, others: n("otherEntries") });
    case "RULE-FO-08":
      return t("portal.integrity.flag.RULE-FO-08", { endedAt: new Date(d.shiftEndsAt ?? 0), minutes: n("graceMinutes") });
    case "RULE-FO-09":
      return t("portal.integrity.flag.RULE-FO-09", { part, reason: d.reason ?? "", deactivatedAt: new Date(d.deactivatedAt ?? 0) });
    case "RULE-FO-10":
      return t("portal.integrity.flag.RULE-FO-10", { minutes: n("validMinutes") });
    case "RULE-FO-11":
      return t("portal.integrity.flag.RULE-FO-11", { cause: d.cause ?? "" });
    case "RULE-WB-01":
      return t("portal.integrity.flag.RULE-WB-01", { plate: d.plate ?? "", measured: n("measured"), registered: n("registered"), percent: n("percent"), tolerance: n("tolerance") });
    case "RULE-WB-02":
      return t("portal.integrity.flag.RULE-WB-02", { plate: d.plate ?? "", net: n("net"), payload: n("payload") });
    case "RULE-WB-03":
      return t("portal.integrity.flag.RULE-WB-03", { minutes: n("minutes"), minimum: n("minimum") });
    case "RULE-WB-04":
      return t("portal.integrity.flag.RULE-WB-04", { at: new Date(d.at ?? 0), margin: n("margin") });
    case "RULE-WB-05":
      return t("portal.integrity.flag.RULE-WB-05", { part: d.part ?? "" });
    case "RULE-WB-06":
      return t("portal.integrity.flag.RULE-WB-06", { name: d.name ?? "", reversed: n("reversed"), tickets: n("tickets"), median: n("median"), days: n("days") });
    case "RULE-WB-07":
      return t("portal.integrity.flag.RULE-WB-07", { by: d.by ?? "", reason: d.reason ?? "" });
    default:
      return t("portal.integrity.flag.RULE-FO-07", { type: d.type ?? "" });
  }
}
