import { useCallback, useEffect, useRef, useState } from "react";
import { ArrowLeft, Check } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { StoredAsset } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import { LabelScanner } from "./LabelScanner";
import type { MachineLookup, QrScanner } from "./machines";

function MachineCard({ machine }: { machine: StoredAsset }) {
  const { t } = useTranslation();
  const details = [machine.make, machine.model, machine.plate].filter(Boolean).join(" · ");
  return (
    <section aria-label={t("field.machines.selected")} className="flex flex-col gap-1 rounded-xl border-[length:var(--karry-border-width)] border-primary bg-surface p-4">
      <p className="font-mono text-2xl font-bold">{machine.code}</p>
      <p className="text-lg font-semibold">{machine.name}</p>
      {details && <p className="text-text-muted">{details}</p>}
    </section>
  );
}

/** What the tablet answers to a scan or to typed text, until a machine is selected. */
function Answer({ lookup, onSelect }: { lookup: MachineLookup | null; onSelect: (machine: StoredAsset) => void }) {
  const { t } = useTranslation();
  switch (lookup?.kind) {
    case "unknown-label": return <p role="alert" className="font-medium text-danger">{t("field.machines.unknownLabel")}</p>;
    case "search": return <Results machines={lookup.machines} onSelect={onSelect} />;
    default: return null;
  }
}

function Results({ machines, onSelect }: { machines: readonly StoredAsset[]; onSelect: (machine: StoredAsset) => void }) {
  const { t } = useTranslation();
  return machines.length === 0 ? <p>{t("field.machines.none")}</p> : (
    <ul aria-label={t("field.machines.results")} className="flex flex-col gap-2">
      {machines.map((machine) => (
        <li key={machine.id}>
          <Button block variant="secondary" onClick={() => { onSelect(machine); }} className="justify-start text-start">
            <span className="font-mono font-bold">{machine.code}</span>
            <span>{machine.name}</span>
          </Button>
        </li>
      ))}
    </ul>
  );
}

/**
 * "Find a machine" (P1.15, ADR-0028 §5): scan its QR label with the back camera, or type its code, name or label; the
 * answer comes from the tablet's reference data, with or without network. Phase 2 forms open this to pick a machine.
 */
export function MachineFinder({ find, scanner, onBack, onChoose, title, who }: {
  /** Looks a scan or typed text up in the tablet's reference data (`findMachine`). */
  find: (text: string) => Promise<MachineLookup>;
  scanner: QrScanner | null;
  onBack: () => void;
  /** Given, a form uses the finder to pick its machine: the selected machine gets a "use this machine" button. */
  onChoose?: (machine: StoredAsset) => void;
  /** The heading, when a form opens the finder. */
  title?: string;
  /** Who is unlocked, shown on every screen of the tablet (T-01). */
  who: string;
}) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const [lookup, setLookup] = useState<MachineLookup | null>(null);
  const [selected, setSelected] = useState<StoredAsset | null>(null);

  // Each keystroke looks up again: only the answer to the latest one is shown, whatever order they come back in.
  const latest = useRef(0);
  const look = useCallback(async (value: string) => {
    const asked = ++latest.current;
    const found = await find(value);
    if (asked === latest.current) {
      setLookup(found);
      setSelected(found.kind === "label" ? found.machine : null);
    }
  }, [find]);

  // The site's machines are listed before anything is typed: on most sites they are few, and a tap is quicker.
  useEffect(() => { void look(""); }, [look]);

  const scanned = useCallback((code: string) => {
    setText(code.trim());
    void look(code);
  }, [look]);

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <header className="flex items-center gap-3">
        <Button variant="secondary" onClick={onBack} aria-label={t("field.machines.back")}>
          <ArrowLeft aria-hidden className="size-6 rtl:-scale-x-100" />
        </Button>
        <h1 className="flex-1 text-3xl font-bold">{title ?? t("field.machines.title")}</h1>
        <p className="font-semibold">{who}</p>
      </header>
      {scanner && <LabelScanner scanner={scanner} camera={t("field.machines.camera")} failed={t("field.machines.cameraFailed")} onCode={scanned} />}
      <TextField label={t("field.machines.search")} description={t(scanner ? "field.machines.searchHelp" : "field.machines.searchHelpNoCamera")}
        value={text} onChange={(e) => { setText(e.target.value); void look(e.target.value); }}
        autoCapitalize="characters" autoComplete="off" spellCheck={false} />
      {selected && <MachineCard machine={selected} />}
      {selected && onChoose && (
        <Button block onClick={() => { onChoose(selected); }} className="min-h-16 text-xl">
          <Check aria-hidden className="size-6" />
          {t("field.machines.choose")}
        </Button>
      )}
      {!selected && <Answer lookup={lookup} onSelect={setSelected} />}
    </div>
  );
}
