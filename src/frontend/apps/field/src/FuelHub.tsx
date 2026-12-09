import { useEffect, useState } from "react";
import { ArrowLeft, Droplets, Fuel, HandCoins, Tractor, Truck } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { FuelStorageRow } from "@karry/offline";
import { Button } from "@karry/ui";
import { FuelDelivery } from "./FuelDelivery";
import { FuelDispense } from "./FuelDispense";
import { FuelDip } from "./FuelDip";
import { FuelOtherUse } from "./FuelOtherUse";
import type { FormEnvironment } from "./StartShift";

type Action = "dip" | "delivery" | "dispense" | "otherUse";

/** What the hub has signed, for the home's notice. */
export type FuelSaved = "dip" | "delivery" | "dispense" | "otherUse";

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

/** The storages to choose from, or why there are none (yet). */
function StorageList({ storages, onChoose }: { storages: FuelStorageRow[] | null; onChoose: (storage: FuelStorageRow) => void }) {
  const { t } = useTranslation();
  if (storages === null) {
    return null;
  }

  if (storages.length === 0) {
    return <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.fuel.none")}</p>;
  }

  return <>{storages.map((row) => <StorageButton key={row.id} storage={row} onChoose={() => { onChoose(row); }} />)}</>;
}

/** What the tablet can sign on a chosen storage (the dip, the delivery, the refuel and the other use). */
function ActionList({ onChoose }: { onChoose: (action: Action) => void }) {
  const { t } = useTranslation();
  return (
    <>
      <Button block onClick={() => { onChoose("dip"); }} className="min-h-20 text-xl">
        <Droplets aria-hidden className="size-8" />
        {t("field.fuel.action.dip")}
      </Button>
      <Button block onClick={() => { onChoose("delivery"); }} className="min-h-20 text-xl">
        <Truck aria-hidden className="size-8" />
        {t("field.fuel.action.delivery")}
      </Button>
      <Button block onClick={() => { onChoose("dispense"); }} className="min-h-20 text-xl">
        <Tractor aria-hidden className="size-8" />
        {t("field.fuel.action.dispense")}
      </Button>
      <Button block variant="secondary" onClick={() => { onChoose("otherUse"); }} className="min-h-20 text-xl">
        <HandCoins aria-hidden className="size-8" />
        {t("field.fuel.action.otherUse")}
      </Button>
    </>
  );
}

/** The screen of an action on a storage; null when none is chosen. */
function ActionScreen({ environment, chosen, done }: { environment: FormEnvironment; chosen: { storage: FuelStorageRow; action: Action | null }; done: { onDone: (saved: FuelSaved) => void; onCancel: () => void } }) {
  const { storage, action } = chosen;
  if (action === "dip") {
    return <FuelDip environment={environment} storage={storage} onDone={() => { done.onDone("dip"); }} onCancel={done.onCancel} />;
  }

  if (action === "delivery") {
    return <FuelDelivery environment={environment} storage={storage} onDone={() => { done.onDone("delivery"); }} onCancel={done.onCancel} />;
  }

  if (action === "dispense") {
    return <FuelDispense environment={environment} storage={storage} onDone={() => { done.onDone("dispense"); }} onCancel={done.onCancel} />;
  }

  return action === "otherUse" ? <FuelOtherUse environment={environment} storage={storage} onDone={() => { done.onDone("otherUse"); }} onCancel={done.onCancel} /> : null;
}

/**
 * The fuel entry of the field home (US-P3-FUEL-01): the site's tanks and bowsers as the tablet keeps them, then what to
 * record on the chosen one. Only what the tablet can sign is offered: no button that does nothing (UX-16).
 */
export function FuelHub({ environment, onDone, onBack }: { environment: FormEnvironment; onDone: (saved: FuelSaved) => void; onBack: () => void }) {
  const { t } = useTranslation();
  const storages = useStorages(environment);
  const [chosen, setChosen] = useState<{ storage: FuelStorageRow; action: Action | null } | null>(null);

  if (chosen?.action) {
    return <ActionScreen environment={environment} chosen={chosen} done={{ onDone, onCancel: () => { setChosen({ storage: chosen.storage, action: null }); } }} />;
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <HubHeader title={chosen?.storage.code ?? t("field.fuel.title")} session={environment.session} onBack={chosen === null ? onBack : () => { setChosen(null); }} />
      {chosen === null
        ? <StorageList storages={storages} onChoose={(storage) => { setChosen({ storage, action: null }); }} />
        : <ActionList onChoose={(action) => { setChosen({ storage: chosen.storage, action }); }} />}
    </div>
  );
}
