import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { CircleCheck, Lock, Scale, Truck } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { searchTrucks, type DeskTicketRecord, type OpenTruckRecord, type TruckRow } from "@karry/offline";
import { Button, StatusChip, TextField } from "@karry/ui";
import { openTrucks } from "./passOneRules";
import { PassOne, type Correcting, type PassOneEnvironment } from "./PassOne";
import { PassTwo } from "./PassTwo";
import { ticketNumberText } from "./deskTickets";
import { noteTicketTime, workClock } from "./deskTiming";
import { RecentTickets } from "./RecentTickets";
import type { CorrectTicket } from "./TicketReversal";
import { PrintButtons } from "./TicketPrint";
import { DayClose } from "./DayClose";

/** Finds the desk's trucks by any part of the plate (`searchTrucks` over the tablet's data). */
export type TruckSearch = (text: string) => Promise<TruckRow[]>;

/** A mass in kg as the desk shows it (the row holds a decimal string), in the person's language. */
function useKg() {
  const { i18n } = useTranslation();
  return (value: string) => new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 0 }).format(Number(value));
}

/** The chosen truck: plate, whether someone verified it, its registered tare and its legal payload. */
function TruckCard({ truck }: { truck: TruckRow }) {
  const { t } = useTranslation();
  const kg = useKg();
  return (
    <section aria-label={t("field.desk.selected")} className="flex flex-col gap-2 rounded-xl border-[length:var(--karry-border-width)] border-primary bg-surface p-4">
      <div className="flex flex-wrap items-center gap-3">
        <p className="font-mono text-3xl font-bold" translate="no">{truck.plate}</p>
        {truck.status === "unverified" && <StatusChip status="warning">{t("field.desk.unverified")}</StatusChip>}
      </div>
      <p>
        {truck.tareKg && truck.tareOn
          ? t("field.desk.tare", { value: kg(truck.tareKg), on: new Date(`${truck.tareOn}T12:00:00Z`) })
          : t("field.desk.noTare")}
      </p>
      {truck.maxPayloadKg && <p>{t("field.desk.payload", { value: kg(truck.maxPayloadKg) })}</p>}
    </section>
  );
}

/**
 * The plate search (US-P3-WB-01): the weighmaster types the characters they read, anywhere in the plate; Enter takes
 * the first truck found. Works without network, over the trucks the desk downloaded.
 */
function PlateSearch({ search, onSelect }: { search: TruckSearch; onSelect: (truck: TruckRow | null, weigh: boolean) => void }) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  // The trucks found and the text they were found for: Enter never takes a truck found for earlier keystrokes.
  const [found, setFound] = useState<{ text: string; trucks: TruckRow[] }>({ text: "", trucks: [] });
  // Only the answer to the latest keystroke is shown, whatever order the answers come back in.
  const latest = useRef(0);
  const look = useCallback(async (value: string) => {
    const asked = ++latest.current;
    const trucks = await search(value);
    if (asked === latest.current) {
      setFound({ text: value, trucks });
    }
  }, [search]);

  return (
    <div className="flex flex-col gap-3">
      <TextField
        label={t("field.desk.plate")}
        description={t("field.desk.plateHint")}
        value={text}
        autoFocus
        autoCapitalize="characters"
        autoComplete="off"
        spellCheck={false}
        onChange={(e) => { setText(e.target.value); onSelect(null, false); void look(e.target.value); }}
        onKeyDown={(e) => {
          if (e.key === "Enter") {
            e.preventDefault();
            void (found.text === text ? Promise.resolve(found.trucks) : search(text)).then((trucks) => { if (trucks[0]) { onSelect(trucks[0], true); } });
          }
        }}
      />
      {text.trim() !== "" && found.text === text && (found.trucks.length === 0
        ? <p role="status">{t("field.desk.noTruck")}</p>
        : (
            <ul aria-label={t("field.desk.results")} className="grid gap-2 sm:grid-cols-2">
              {found.trucks.map((truck) => (
                <li key={truck.id}>
                  <Button block variant="secondary" onClick={() => { onSelect(truck, false); }} className="justify-start font-mono text-xl">
                    <Truck aria-hidden className="size-6" />
                    {truck.plate}
                  </Button>
                </li>
              ))}
            </ul>
          ))}
    </div>
  );
}

/** The trucks on their first pass, oldest first: the weighmaster sees at once who waits to come back on the scale. */
function OpenTrucks({ open, onSelect }: { open: OpenTruckRecord[]; onSelect: (truckId: string) => void }) {
  const { t } = useTranslation();
  const kg = useKg();
  return (
    <section aria-label={t("field.desk.openTrucks")} className="flex flex-col gap-2 rounded-xl border-[length:var(--karry-border-width)] border-border bg-surface p-4">
      <h2 className="text-xl font-semibold">{t("field.desk.openTrucks")}</h2>
      {open.length === 0
        ? <p className="text-text-muted">{t("field.desk.noOpenTruck")}</p>
        : (
            <ul className="flex flex-col gap-2">
              {open.map((o) => (
                <li key={o.id}>
                  <Button block variant="secondary" onClick={() => { onSelect(o.truckId); }} className="justify-between">
                    <span className="font-mono font-bold" translate="no">{o.plate}</span>
                    <span>{t("field.desk.openSince", { value: kg(o.firstPass.kg), at: new Date(o.firstPass.at) })}</span>
                  </Button>
                </li>
              ))}
            </ul>
          )}
    </section>
  );
}

/** The ticket just signed: its number (final, or provisional until the desk is online), and that it leaves with the next sync. */
function SignedNotice({ ticket }: { ticket: DeskTicketRecord }) {
  const { t } = useTranslation();
  const key = "number" in ticket.number ? "field.desk.signed" : "field.desk.signedProvisional";
  return (
    <div className="flex flex-col gap-3 rounded-xl bg-success-soft p-4">
      <p role="status" className="flex items-center gap-2 text-lg font-medium">
        <CircleCheck aria-hidden className="size-6 shrink-0 text-success" />
        {t(key, { number: ticketNumberText(ticket.number) })}
      </p>
      <PrintButtons ticket={ticket} />
    </div>
  );
}

/**
 * The corrected ticket of a reversed one (P3.6 slice 5, ADR-0051 §3): the same truck, found by its plate, weighed again;
 * null when the desk no longer has the truck.
 */
async function correctionOf(db: PassOneEnvironment["db"], ticket: DeskTicketRecord): Promise<{ truck: TruckRow; correcting: Correcting } | null> {
  const { reversal } = ticket;
  const truck = (await searchTrucks(db, ticket.plate)).find((found) => found.plate === ticket.plate);
  if (!reversal || !truck) {
    return null;
  }

  return { truck, correcting: { corrects: { ticketId: ticket.id, reversalId: reversal.id }, number: ticketNumberText(ticket.number) } };
}

/** The chosen truck and what comes next: its first pass (correcting a reversed ticket, maybe), or (open already) its second pass. */
function ChosenTruck({ environment, truck, open, weighing, onWeigh, onDone }: {
  environment: PassOneEnvironment; truck: TruckRow; open: OpenTruckRecord | undefined; weighing: Weighing; onWeigh: () => void;
  onDone: { elapsed: () => number; kept: () => void; cancelled: () => void; signed: (ticket: DeskTicketRecord) => void };
}) {
  const { t } = useTranslation();
  if (weighing.now && !open) {
    return <PassOne environment={environment} truck={truck} correcting={weighing.correcting} elapsed={onDone.elapsed} onKept={onDone.kept} onCancel={onDone.cancelled} />;
  }

  return (
    <>
      <TruckCard truck={truck} />
      {open
        ? <PassTwo key={open.id} environment={environment} open={open} truck={truck} onSigned={onDone.signed} />
        : (
            <Button onClick={onWeigh} className="min-h-16 text-xl">
              <Scale aria-hidden className="size-7" />
              {t("field.desk.weighPassOne")}
            </Button>
          )}
    </>
  );
}

/**
 * The desk's clock (P3.5 slice 10, TC-P3-WB-020): `begin` at the first thing done for a truck; the first pass's time
 * kept with the open truck, the truck's whole time on the ticket's print copy when it is signed.
 */
function useDeskClock(db: PassOneEnvironment["db"]) {
  const [clock] = useState(() => workClock());
  return {
    begin: clock.begin,
    elapsed: clock.elapsed,
    stop: clock.stop,
    signed: (ticket: DeskTicketRecord, open: OpenTruckRecord | undefined) => {
      const time = { firstPassMs: open?.firstPassMs, secondPassMs: clock.stop(), online: navigator.onLine };
      return noteTicketTime(db, ticket, time).catch(() => ticket);
    },
  };
}

/** Whether the chosen truck is on the scale now, and the reversed ticket this weighing corrects, if any. */
interface Weighing {
  now: boolean;
  correcting: Correcting | null;
}

/** The desk's work: the truck chosen, the trucks between their two passes and the ticket just signed. */
function useWeighing(db: PassOneEnvironment["db"]) {
  const [truck, setTruck] = useState<TruckRow | null>(null);
  const [weighing, setWeighing] = useState<Weighing>({ now: false, correcting: null });
  const [open, setOpen] = useState<OpenTruckRecord[]>([]);
  const [signed, setSigned] = useState<DeskTicketRecord | null>(null);
  const refresh = useCallback(() => { void openTrucks(db).then(setOpen); }, [db]);
  useEffect(refresh, [refresh]);
  const search = useCallback((text: string) => searchTrucks(db, text), [db]);
  const clock = useDeskClock(db);
  const chosenOpen = truck ? open.find((o) => o.truckId === truck.id) : undefined;
  const begin = (chosen: TruckRow | null, next: Weighing) => { clock.begin(); setTruck(chosen); setWeighing(next); };
  const setNow = (now: boolean) => { setWeighing((current) => ({ ...current, now })); };
  const stop = () => { clock.stop(); setNow(false); refresh(); };
  return {
    truck, chosenOpen, weighing, open, signed, search,
    select: (chosen: TruckRow | null, now: boolean) => { begin(chosen, { now, correcting: null }); },
    correct: ({ ticket }: Parameters<CorrectTicket>[0]) => {
      void correctionOf(db, ticket).then((found) => { if (found) { begin(found.truck, { now: true, correcting: found.correcting }); } });
    },
    weigh: () => { setNow(true); },
    done: {
      elapsed: clock.elapsed,
      kept: stop,
      cancelled: stop,
      signed: (ticket: DeskTicketRecord) => { void clock.signed(ticket, chosenOpen).then(setSigned); setTruck(null); setNow(false); refresh(); },
    },
  };
}

export interface DeskProps {
  /** Who is unlocked, shown on every screen (T-01). */
  who: string;
  lock: () => void;
  environment: PassOneEnvironment;
  /** The tablet's state: updates, storage, reference data and outbox. */
  status: ReactNode;
}

/**
 * The weighbridge desk (P3.5, ADR-0045 §1): opened instead of the shift screens on a device enrolled as a desk. A wide
 * layout from 1024 px (the weighing on the left, the open trucks and the tablet's state on the right), one column
 * below; keyboard first: Enter in the plate field takes the first truck found and starts its first pass.
 */
export function Desk({ who, lock, environment, status }: DeskProps) {
  const { t } = useTranslation();
  const { db } = environment;
  const [signing] = useState(() => ({ db, userId: environment.userId, appVersion: environment.appVersion }));
  const { truck, chosenOpen, weighing, open, signed, search, select, correct, weigh, done } = useWeighing(db);

  return (
    <div className="mx-auto flex min-h-screen max-w-7xl flex-col gap-6 p-4">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div className="flex flex-col gap-1">
          <h1 className="text-3xl font-bold">{t("field.desk.title")}</h1>
          <p className="text-text-muted">{t("field.desk.subtitle")}</p>
        </div>
        <div className="flex items-center gap-3">
          <p className="font-semibold">{who}</p>
          <Button variant="secondary" onClick={lock}>
            <Lock aria-hidden className="size-5" />
            {t("field.unlock.lock")}
          </Button>
        </div>
      </header>
      <div className="grid gap-6 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <main className="flex flex-col gap-5">
          {signed && <SignedNotice ticket={signed} />}
          <PlateSearch search={search} onSelect={select} />
          {truck && (
            <ChosenTruck environment={environment} truck={truck} open={chosenOpen} weighing={weighing} onWeigh={weigh} onDone={done} />
          )}
        </main>
        <aside aria-label={t("field.desk.state")} className="flex flex-col gap-4">
          <OpenTrucks open={open} onSelect={(truckId) => { void db.trucks.get(truckId).then((found) => { select(found ?? null, false); }); }} />
          <RecentTickets signing={signing} onCorrect={correct} />
          <DayClose signing={signing} />
          {status}
        </aside>
      </div>
    </div>
  );
}
