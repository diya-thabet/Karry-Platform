import { intlLocale, useTranslation } from "@karry/i18n";
import type { IssueCorrection, SignedLine, Store, Unposted } from "./api";
import type { Held } from "./HeldFields";
import { useQuantity } from "./money";
import { Settle } from "./Settle";
import { signedSource } from "./unpostedDraft";

interface CardProps {
  unposted: Unposted;
  store: Store;
  held: Held;
  /** The number of the work order, or the code of the machine. */
  target: string;
}

/** One signed issue: who signed what, why it was not posted, and the way to settle it or how it was settled. */
export function UnpostedCard({ unposted, store, held, target }: CardProps) {
  const { t, i18n } = useTranslation();
  const moment = (at: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(at));
  const people = { issuer: unposted.issuer.name || "—", receiver: unposted.receiver.name || "—" };
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold" translate="no">{t("portal.issues.heading", { target, date: moment(unposted.signedAt) })}</h2>
      <p translate="no">{t("portal.unposted.signedBy", people)}</p>
      {unposted.reason && <p className="text-text-muted" translate="no">{unposted.reason}</p>}
      <Lines unposted={unposted} held={held} />
      <Why unposted={unposted} />
      {unposted.status === "open"
        ? <Settle unposted={unposted} store={store} held={held} />
        : <p className="font-medium">{t(`portal.unposted.settled.${unposted.status}`, { date: unposted.settledAt ? moment(unposted.settledAt) : "—", reason: unposted.closedFor ?? "" })}</p>}
    </li>
  );
}

function Lines({ unposted, held }: { unposted: Unposted; held: Held }) {
  const { t } = useTranslation();
  const sourceText = useSourceText(held);
  const foundOf = (at: number) => unposted.corrections.find((one) => Number(one.line) === at);
  return (
    <ul className="flex flex-col gap-1">
      {unposted.lines.map((line, at) => {
        const found = foundOf(at);
        return (
          <li key={at} translate="no">
            <LineText line={line} held={held} /> {sourceText(line)}
            {found && <span className="font-medium"> · {t("portal.unposted.found", { source: sourceText(found) || "—" })}</span>}
          </li>
        );
      })}
    </ul>
  );
}

function LineText({ line, held }: { line: SignedLine; held: Held }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const sheet = held.items.find((item) => item.id === line.itemId)?.sheet;
  const unit = line.pack ?? (sheet ? t(`portal.items.unit.${sheet.unit}`) : "");
  return <>{sheet ? `${sheet.code} ${sheet.name}` : t("portal.unposted.unknownItem")}: {quantity(line.quantity ?? 0)} {unit}</>;
}

/** The lot, serial numbers and bin of a line, in brackets; nothing when it has none. */
function useSourceText(held: Held) {
  return (line: Pick<SignedLine | IssueCorrection, "binId" | "lot" | "serials">) => {
    const { binId, lot } = signedSource(line);
    const bin = held.bins.find((one) => one.id === binId)?.code ?? "";
    const parts = [lot, ...(line.serials ?? []), bin].filter((part) => part !== "");
    return parts.length > 0 ? `(${parts.join(", ")})` : "";
  };
}

/** Why the stock did not post it, and what else was off when it came. */
function Why({ unposted }: { unposted: Unposted }) {
  const { t, i18n } = useTranslation();
  const key = `errors.${unposted.code}`;
  const flags = unposted.flags.filter((flag) => flag !== "NOT_POSTED");
  return (
    <>
      <p>{t("portal.unposted.why", { reason: i18n.exists(key) ? t(key) : unposted.code })}</p>
      {flags.length > 0 && <ul className="list-disc ps-5 text-text-muted">{flags.map((flag) => <li key={flag}>{t(`portal.unposted.flag.${flag}`)}</li>)}</ul>}
    </>
  );
}
