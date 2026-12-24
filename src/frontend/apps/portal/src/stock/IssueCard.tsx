import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import type { Issue, StockReturn, Store } from "./api";
import { linesOut, type LineOut } from "./issueDraft";
import { useMoney, useQuantity } from "./money";
import { ReturnForm } from "./ReturnForm";

interface CardProps {
  issue: Issue;
  returns: readonly StockReturn[];
  /** The number of the work order, or the code of the machine. */
  target: string;
  /** The store parts may come back to; none when this person does not move its stock. */
  store: Store | null;
}

/** One issue: what left and for what, what of it came back, and the way to take back what was not used. */
export function IssueCard({ issue, returns, target, store }: CardProps) {
  const { t, i18n } = useTranslation();
  const money = useMoney();
  const [returning, setReturning] = useState(false);
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(issue.issuedAt));
  const lines = linesOut(issue, returns);
  const out = lines.filter((line) => line.out > 0);
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold" translate="no">{t("portal.issues.heading", { target, date: day })}</h2>
      {issue.reason && <p className="text-text-muted">{issue.reason}</p>}
      <ul className="flex flex-col gap-1">
        {lines.map((line) => <IssuedLine key={line.line} line={line} serials={issue.lines[line.line]?.serials ?? []} />)}
      </ul>
      {issue.total !== undefined && issue.total !== null && <p>{t("portal.issues.total", { total: money(issue.total, issue.currency) })}</p>}
      {store && out.length > 0 && (returning
        ? <ReturnForm store={store} issueId={issue.id} lines={out} onDone={() => { setReturning(false); }} />
        : <div><Button type="button" variant="secondary" onClick={() => { setReturning(true); }}>{t("portal.issues.return")}</Button></div>)}
    </li>
  );
}

function IssuedLine({ line, serials }: { line: LineOut; serials: readonly string[] }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const back = line.issued - line.out;
  return (
    <li translate="no">
      {line.itemCode}: {quantity(line.issued)} {t(`portal.items.unit.${line.unit}`)}
      {serials.length > 0 ? ` (${serials.join(", ")})` : ""}
      {back > 0 ? ` · ${t("portal.issues.back", { quantity: quantity(back) })}` : ""}
    </li>
  );
}
