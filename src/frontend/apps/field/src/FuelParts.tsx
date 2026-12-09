import { Suspense } from "react";
import { ArrowLeft, Camera as CameraIcon, CircleCheck, RotateCcw } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { FuelStorageRow } from "@karry/offline";
import { Button } from "@karry/ui";
import type { Photo } from "./camera";
import type { Estimate } from "./fuelStock";
import { PhotoCapture } from "./lazyParts";
import { PartBoundary } from "./PartBoundary";
import type { FormEnvironment } from "./StartShift";

export function EstimateLine({ estimate }: { estimate: Estimate }) {
  const { t } = useTranslation();
  if ("litres" in estimate) {
    return <p role="status" className="text-xl font-semibold">{t("field.fuel.dip.estimate", { litres: Number(estimate.litres) })}</p>;
  }

  return <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{t(estimate.none === "no_table" ? "field.fuel.dip.noTable" : "field.fuel.dip.outOfTable")}</p>;
}

export function PhotoStep({ environment, label, onPhoto, onCancel }: { environment: FormEnvironment; label: string; onPhoto: (photo: Photo) => void; onCancel: () => void }) {
  const { t } = useTranslation();
  return (
    <PartBoundary fallback={<p role="alert" className="font-medium text-danger">{t("field.start.partMissing")}</p>}>
      <Suspense fallback={<p>{t("field.start.loading")}</p>}>
        <PhotoCapture camera={environment.camera} take={environment.take} label={label} onPhoto={onPhoto} onCancel={onCancel} />
      </Suspense>
    </PartBoundary>
  );
}

export function StorageCard({ storage }: { storage: FuelStorageRow }) {
  const { t } = useTranslation();
  return (
    <section aria-label={t("field.fuel.storage")} className="flex flex-col gap-1 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4">
      <p className="font-mono text-2xl font-bold">{storage.code}</p>
      <p className="text-lg">{storage.name}</p>
      <p>{t("field.fuel.capacity", { litres: storage.capacityLitres })}</p>
    </section>
  );
}

/** The top of a fuel screen: back, title and who has the tablet. */
export function FuelHeader({ title, session, back }: { title: string; session: FormEnvironment["session"]; back: { label: string; onBack: () => void } }) {
  const { t } = useTranslation();
  return (
    <header className="flex flex-wrap items-center gap-3">
      <Button variant="secondary" onClick={back.onBack} aria-label={back.label}>
        <ArrowLeft aria-hidden className="size-6 rtl:-scale-x-100" />
      </Button>
      <h1 className="flex-1 text-3xl font-bold">{title}</h1>
      <p className="font-semibold">{t("field.unlock.user", { name: session.name, employeeId: session.employeeId })}</p>
    </header>
  );
}

/** A photo to take: the button (or the retake) and, once taken, the confirmation. */
export function PhotoButton({ taken, takeLabel, takenLabel, onClick }: { taken: boolean; takeLabel: string; takenLabel: string; onClick: () => void }) {
  const { t } = useTranslation();
  return (
    <>
      <Button block variant={taken ? "secondary" : "primary"} onClick={onClick} className="min-h-16 text-xl">
        {taken ? <RotateCcw aria-hidden className="size-6" /> : <CameraIcon aria-hidden className="size-6" />}
        {taken ? t("field.fuel.retakePhoto") : takeLabel}
      </Button>
      {taken && <p className="flex items-center gap-2 font-medium text-success"><CircleCheck aria-hidden className="size-5" />{takenLabel}</p>}
    </>
  );
}
