import { useCallback, useEffect, useState } from "react";
import { CalendarCheck } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { watchQuery, type OutboxRecord } from "@karry/offline";
import { Button, StatusChip, TextField } from "@karry/ui";
import { localDay, namedLines, readDay, signClose, type DaySummary, type NamedLine } from "./closeDay";
import { refusalReasons } from "./refusals";
import type { DeskSigning } from "./signTicket";

/** A net in whole kg, in the person's language. */
function useKg() {
  const { i18n } = useTranslation();
  return (value: number) => new Intl.NumberFormat(intlLocale(i18n.language)).format(value);
}

/** One list of the totals' lines: per product or per customer, walk-in sales named as such. */
function Lines({ title, lines }: { title: string; lines: NamedLine[] }) {
  const { t } = useTranslation();
  const kg = useKg();
  if (lines.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-col gap-1">
      <h4 className="font-semibold">{title}</h4>
      <ul className="flex flex-col gap-1">
        {lines.map((line) => (
          <li key={line.id ?? "walk-in"} className="flex justify-between gap-2">
            <span>{line.name ?? (line.id === null ? t("field.close.walkIn") : t("field.close.unknown"))}</span>
            <span className="font-mono">{t("field.close.line", { tickets: line.tickets, value: kg(line.netKg) })}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** The day's totals as the server counted them: what the weighmaster signs. */
function Totals({ signing, summary }: { signing: DeskSigning; summary: DaySummary }) {
  const { t } = useTranslation();
  const kg = useKg();
  const [named, setNamed] = useState<{ products: NamedLine[]; customers: NamedLine[] } | null>(null);
  useEffect(() => { void namedLines(signing.db, summary.totals).then(setNamed); }, [signing.db, summary.totals]);
  const { totals } = summary;
  return (
    <div className="flex flex-col gap-2">
      <p className="text-lg font-medium">{t("field.close.total", { tickets: totals.tickets, value: kg(totals.netKg) })}</p>
      {totals.reversed > 0 && <p className="text-text-muted">{t("field.close.reversed", { count: totals.reversed })}</p>}
      {named && <Lines title={t("field.close.products")} lines={named.products} />}
      {named && <Lines title={t("field.close.customers")} lines={named.customers} />}
    </div>
  );
}

/** Where the close's command stands: sending, closed, or refused with the server's reason. */
function CloseState({ command }: { command: OutboxRecord }) {
  const { t } = useTranslation();
  if (command.status === "confirmed") {
    return <StatusChip status="ok">{t("field.close.closed")}</StatusChip>;
  }

  if (command.status !== "rejected") {
    return <StatusChip status="pending">{t("field.close.sending")}</StatusChip>;
  }

  const reason = command.code && command.code in refusalReasons ? t(refusalReasons[command.code] ?? "") : t("field.outbox.reason.other", { code: command.code ?? "?" });
  return <p role="alert" className="text-danger">{reason}</p>;
}

/** The close of the day read: signed once, then followed in the outbox until the server answers. */
function SignClose({ signing, summary, onAnswered }: { signing: DeskSigning; summary: DaySummary; onAnswered: () => void }) {
  const { t } = useTranslation();
  const [commandId, setCommandId] = useState<string | null>(null);
  const [command, setCommand] = useState<OutboxRecord | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => (commandId ? watchQuery(async () => (await signing.db.outbox.get(commandId)) ?? null, setCommand) : undefined), [signing.db, commandId]);
  const confirmed = command?.status === "confirmed";
  useEffect(() => { if (confirmed) { onAnswered(); } }, [confirmed, onAnswered]);
  const sign = () => { void signClose(signing, summary).then((queued) => { setCommandId(queued.commandId); }, () => { setFailed(true); }); };

  if (command) {
    return <CloseState command={command} />;
  }

  return (
    <>
      {failed && <p role="alert" className="text-danger">{t("field.close.signFailed")}</p>}
      <Button onClick={sign} disabled={commandId !== null}>
        <CalendarCheck aria-hidden className="size-5" />
        {t("field.close.sign")}
      </Button>
    </>
  );
}

/** A day already closed: when, and the totals that were signed. */
function Closed({ signing, summary }: { signing: DeskSigning; summary: DaySummary }) {
  const { t } = useTranslation();
  const close = summary.close;
  if (!close) {
    return null;
  }

  return (
    <div className="flex flex-col gap-2">
      <StatusChip status="ok">{t("field.close.closedAt", { at: new Date(close.closedAt) })}</StatusChip>
      <Totals signing={signing} summary={{ ...summary, totals: close.totals }} />
    </div>
  );
}

/**
 * The daily close at the desk (ADR-0051 §6, TC-P3-WB-022): online, the weighmaster reads the site's day from the server
 * and signs its totals; the close leaves at once. A ticket of that day synced later is kept and flagged for a
 * controller. Offline, the day cannot be read and nothing is signed.
 */
export function DayClose({ signing, send = fetch }: { signing: DeskSigning; send?: typeof fetch }) {
  const { t } = useTranslation();
  const [day, setDay] = useState(() => localDay((signing.now ?? (() => new Date()))()));
  const [summary, setSummary] = useState<DaySummary | null>(null);
  const [offline, setOffline] = useState(false);
  const read = useCallback(() => {
    void readDay(signing.db, day, send).then((found) => { setSummary(found); setOffline(found === null); });
  }, [signing.db, day, send]);

  return (
    <section aria-label={t("field.close.title")} className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-border bg-surface p-4">
      <h2 className="text-xl font-semibold">{t("field.close.title")}</h2>
      <TextField type="date" label={t("field.close.day")} value={day} onChange={(e) => { setDay(e.target.value); setSummary(null); }} />
      <Button variant="secondary" onClick={read}>{t("field.close.read")}</Button>
      {offline && <p role="alert">{t("field.close.offline")}</p>}
      {summary?.close && <Closed signing={signing} summary={summary} />}
      {summary && !summary.close && (
        <>
          <Totals signing={signing} summary={summary} />
          <SignClose key={summary.totalsHash} signing={signing} summary={summary} onAnswered={read} />
        </>
      )}
    </section>
  );
}
