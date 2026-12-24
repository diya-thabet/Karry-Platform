import { intlLocale, useTranslation } from "@karry/i18n";
import type { Opening } from "./api";
import { Decision, type DecisionProps } from "./Decision";
import { useMoney, useQuantity } from "./money";

interface CardProps extends DecisionProps {
  opening: Opening;
  /** Whether this person may decide it: allowed to, and not the person who submitted it. */
  decidable: boolean;
}

/** One opening balance: its lines, who submitted it, and for the one waiting, the way to approve or reject it. */
export function OpeningCard({ opening, decidable, busy, onApprove, onReject }: CardProps) {
  const { t, i18n } = useTranslation();
  const money = useMoney();
  const quantity = useQuantity();
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(opening.submittedAt));
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h3 className="font-semibold">{t("portal.openings.heading", { date: day, status: t(`portal.openings.status.${opening.status}`) })}</h3>
      <ul className="flex flex-col gap-1">
        {opening.lines.map((line, index) => (
          <li key={index} translate="no">
            {line.itemCode}: {quantity(line.quantity)} {t(`portal.items.unit.${line.unit}`)}
            {line.unitPrice !== undefined && line.unitPrice !== null ? ` · ${money(line.unitPrice, opening.currency)}` : ""}
          </li>
        ))}
      </ul>
      {opening.total !== undefined && opening.total !== null && <p>{t("portal.openings.total", { total: money(opening.total, opening.currency) })}</p>}
      {opening.reason && <p className="text-text-muted">{t("portal.openings.reason", { reason: opening.reason })}</p>}
      {opening.status === "submitted" && decidable && <Decision busy={busy} onApprove={onApprove} onReject={onReject} />}
    </li>
  );
}
