import { useEffect, useState } from "react";
import { ArrowLeft, Droplets, Fuel } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { FuelStorageRow } from "@karry/offline";
import { Button } from "@karry/ui";
import { FuelDip } from "./FuelDip";
import type { FormEnvironment } from "./StartShift";

type Action = "dip";

function StorageButton({ storage, onChoose }: { storage: FuelStorageRow; onChoose: () => void }) {
  return (
    <Button block variant="secondary" onClick={onChoose} className="min-h-20 justify-start text-xl">
      <Fuel aria-hidden className="size-8" />
      <span className="flex flex-col items-start"><span className="font-mono font-bold">{storage.code}</span><span className="text-base font-medium">{storage.name}</span></span>
    </Button>
  );
}

function HubHeader({ title, session, onBack }: { title: string; session: FormEnvironment["session"]; onBack: () => void }) {
  const { t } = useTranslation();
  return (
    <header className="flex flex-wrap items-center gap-3">
      <Button variant="secondary" onClick={onBack} aria-label={t("field.fuel.back")}>
        <ArrowLeft aria-hidden className="size-6 rtl:-scale-x-100" />
      </Button>
      <h1 className="flex-1 text-3xl font-bold">{title}</h1>
      <p className="font-semibold">{t("field.unlock.user", { name: session.name, employeeId: session.employeeId })}</p>
    </header>
  );
}

/** The site's storages, as the tablet keeps them, sorted by code; null until they are read. */
function useStorages(environment: FormEnvironment): FuelStorageRow[] | null {
  const { db } = environment;
  const [storages, setStorages] = useState<FuelStorageRow[] | null>(null);
  useEffect(() => {
    void db.fuelStorages.toArray().then((rows) => { setStorages(rows.sort((a, b) => a.code.localeCompare(b.code))); });
  }, [db]);
  return storages;
}

/**
 * The fuel entry of the field home (US-P3-FUEL-01): the site's tanks and bowsers as the tablet keeps them, then what to
 * record on the chosen one. Only what the tablet can sign is offered: no button that does nothing (UX-16).
 */
export function FuelHub({ environment, onDone, onBack }: { environment: FormEnvironment; onDone: () => void; onBack: () => void }) {
  const { t } = useTranslation();
  const storages = useStorages(environment);
  const [storage, setStorage] = useState<FuelStorageRow | null>(null);
  const [action, setAction] = useState<Action | null>(null);

  if (storage !== null && action === "dip") {
    return <FuelDip environment={environment} storage={storage} onDone={onDone} onCancel={() => { setAction(null); }} />;
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <HubHeader title={storage === null ? t("field.fuel.title") : storage.code} session={environment.session} onBack={storage === null ? onBack : () => { setStorage(null); }} />
      {storages?.length === 0 && <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.fuel.none")}</p>}
      {storage === null && storages?.map((row) => <StorageButton key={row.id} storage={row} onChoose={() => { setStorage(row); }} />)}
      {storage !== null && (
        <Button block onClick={() => { setAction("dip"); }} className="min-h-20 text-xl">
          <Droplets aria-hidden className="size-8" />
          {t("field.fuel.action.dip")}
        </Button>
      )}
    </div>
  );
}
