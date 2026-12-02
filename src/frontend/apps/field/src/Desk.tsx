import { useCallback, useRef, useState, type ReactNode } from "react";
import { Lock, Truck } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { TruckRow } from "@karry/offline";
import { Button, StatusChip, TextField } from "@karry/ui";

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
function PlateSearch({ search, onSelect }: { search: TruckSearch; onSelect: (truck: TruckRow | null) => void }) {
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
        onChange={(e) => { setText(e.target.value); onSelect(null); void look(e.target.value); }}
        onKeyDown={(e) => {
          if (e.key === "Enter") {
            e.preventDefault();
            void (found.text === text ? Promise.resolve(found.trucks) : search(text)).then((trucks) => { if (trucks[0]) { onSelect(trucks[0]); } });
          }
        }}
      />
      {text.trim() !== "" && found.text === text && (found.trucks.length === 0
        ? <p role="status">{t("field.desk.noTruck")}</p>
        : (
            <ul aria-label={t("field.desk.results")} className="grid gap-2 sm:grid-cols-2">
              {found.trucks.map((truck) => (
                <li key={truck.id}>
                  <Button block variant="secondary" onClick={() => { onSelect(truck); }} className="justify-start font-mono text-xl">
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

/**
 * The weighbridge desk (P3.5, ADR-0045 §1): opened instead of the shift screens on a device enrolled as a desk. A wide
 * layout from 1024 px (the weighing on the left, the tablet's state on the right), one column below; keyboard first.
 */
export function Desk({ who, lock, search, status }: {
  /** Who is unlocked, shown on every screen (T-01). */
  who: string;
  lock: () => void;
  search: TruckSearch;
  /** The tablet's state: updates, storage, reference data and outbox. */
  status: ReactNode;
}) {
  const { t } = useTranslation();
  const [truck, setTruck] = useState<TruckRow | null>(null);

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
          <PlateSearch search={search} onSelect={setTruck} />
          {truck && <TruckCard truck={truck} />}
        </main>
        <aside aria-label={t("field.desk.state")} className="flex flex-col gap-4">{status}</aside>
      </div>
    </div>
  );
}
