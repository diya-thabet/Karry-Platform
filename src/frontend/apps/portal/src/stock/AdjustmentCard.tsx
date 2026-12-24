import { intlLocale, useTranslation } from "@karry/i18n";
import type { Adjustment } from "./api";
import { Decision, type DecisionProps } from "./Decision";
import { useMoney, useQuantity } from "./money";

interface CardProps extends DecisionProps {
  adjustment: Adjustment;
  /** Whether this person may decide it: allowed to, and not the person who submitted it. */
  decidable: boolean;
}

/** One correction: why, each line with what the store held then, and for the one waiting, the way to approve or reject it. */
export function AdjustmentCard({ adjustment, decidable, ...decision }: CardProps) {
  const { t, i18n } = useTranslation();
  const money = useMoney();
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(adjustment.submittedAt));
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold">{t("portal.openings.heading", { date: day, status: t(`portal.openings.status.${adjustment.status}`) })}</h2>
      <p translate="no">{adjustment.reason}</p>
      <ul className="flex flex-col gap-1">
        {adjustment.lines.map((line, index) => <AdjustedLine key={index} line={line} currency={adjustment.currency} />)}
      </ul>
      {adjustment.total !== undefined && adjustment.total !== null && <p>{t("portal.adjustments.total", { total: money(adjustment.total, adjustment.currency) })}</p>}
      {adjustment.rejectedFor && <p className="text-text-muted">{t("portal.adjustments.rejectedFor", { reason: adjustment.rejectedFor })}</p>}
      {adjustment.status === "submitted" && decidable && <Decision {...decision} />}
    </li>
  );
}

function AdjustedLine({ line, currency }: { line: Adjustment["lines"][number]; currency: string }) {
  const { t } = useTranslation();
  const money = useMoney();
  const quantity = useQuantity();
  const batch = [line.lot, ...(line.serials ?? [])].filter(Boolean).join(", ");
  const change = `${Number(line.quantity) > 0 ? "+" : ""}${quantity(line.quantity)} ${t(`portal.items.unit.${line.unit}`)}`;
  return (
    <li translate="no">
      {line.itemCode}{batch ? ` (${batch})` : ""}: {change} · {t("portal.adjustments.held", { quantity: quantity(line.held) })}
      {line.value !== undefined && line.value !== null ? ` · ${money(line.value, currency)}` : ""}
    </li>
  );
}
