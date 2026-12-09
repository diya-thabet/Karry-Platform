import { useEffect, useState } from "react";
import { ArrowLeft, Droplets, Fuel } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { FuelStorageRow } from "@karry/offline";
import { Button } from "@karry/ui";
import { FuelDip } from "./FuelDip";
import type { FormEnvironment } from "./StartShift";

type Action = "dip";

/**
 * The fuel entry of the field home (US-P3-FUEL-01): the site's tanks and bowsers as the tablet keeps them, then what to
 * record on the chosen one. Only what the tablet can sign is offered: no button that does nothing (UX-16).
 */
export function FuelHub({ environment, onDone, onBack }: { environment: FormEnvironment; onDone: () => void; onBack: () => void }) {
  const { t } = useTranslation();
  const { db, session } = environment;
  const [storages, setStorages] = useState<FuelStorageRow[] | null>(null);
  const [storage, setStorage] = useState<FuelStorageRow | null>(null);
  const [action, setAction] = useState<Action | null>(null);
  useEffect(() => {
    void db.fuelStorages.toArray().then((rows) => { setStorages(rows.sort((a, b) => a.code.localeCompare(b.code))); });
  }, [db]);

  if (storage !== null && action === "dip") {
    return <FuelDip environment={environment} storage={storage} onDone={onDone} onCancel={() => { setAction(null); }} />;
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <header className="flex flex-wrap items-center gap-3">
        <Button variant="secondary" onClick={storage === null ? onBack : () => { setStorage(null); }} aria-label={t("field.fuel.back")}>
          <ArrowLeft aria-hidden className="size-6 rtl:-scale-x-100" />
        </Button>
        <h1 className="flex-1 text-3xl font-bold">{storage === null ? t("field.fuel.title") : storage.code}</h1>
        <p className="font-semibold">{t("field.unlock.user", { name: session.name, employeeId: session.employeeId })}</p>
      </header>

      {storages !== null && storages.length === 0 && <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.fuel.none")}</p>}

      {storage === null && storages?.map((row) => (
        <Button key={row.id} block variant="secondary" onClick={() => { setStorage(row); }} className="min-h-20 justify-start text-xl">
          <Fuel aria-hidden className="size-8" />
          <span className="flex flex-col items-start"><span className="font-mono font-bold">{row.code}</span><span className="text-base font-medium">{row.name}</span></span>
        </Button>
      ))}

      {storage !== null && (
        <Button block onClick={() => { setAction("dip"); }} className="min-h-20 text-xl">
          <Droplets aria-hidden className="size-8" />
          {t("field.fuel.action.dip")}
        </Button>
      )}
    </div>
  );
}
