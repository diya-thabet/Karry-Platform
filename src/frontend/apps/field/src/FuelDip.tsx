import { Suspense, useEffect, useState } from "react";
import { ArrowLeft, Camera as CameraIcon, CircleCheck, RotateCcw } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { uuidv7, type FuelStorageRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import type { Photo } from "./camera";
import { dipCommand, dipMm, dipRecord, dipRecordType } from "./fuelRecords";
import { estimateLitres, type Estimate } from "./fuelStock";
import { PhotoCapture, preloadParts } from "./lazyParts";
import { PartBoundary } from "./PartBoundary";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";

type Step = "form" | "capture" | "review";

/** The tablet's estimate of the dip being typed, from the table in force on the site's day; null until there is a dip to read. */
function useEstimate(environment: FormEnvironment, storageId: string, mm: number | undefined): Estimate | null {
  const { db, device } = environment;
  const now = environment.now ?? (() => new Date());
  const [estimate, setEstimate] = useState<Estimate | null>(null);
  useEffect(() => {
    if (mm === undefined) {
      return;
    }

    let active = true;
    void db.sites.get(device.siteId).then((site) => estimateLitres(db, { storageId, timeZone: site?.timeZone ?? "UTC", dipMm: mm, at: now() })).then((read) => {
      if (active) {
        setEstimate(read);
      }
    });
    return () => { active = false; };
    // The estimate follows the typed dip; the clock is not a reason to read again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [db, device.siteId, storageId, mm]);
  // Nothing to read while the typed dip is not a measure: the last estimate is not shown for it.
  return mm === undefined ? null : estimate;
}

function EstimateLine({ estimate }: { estimate: Estimate }) {
  const { t } = useTranslation();
  if ("litres" in estimate) {
    return <p role="status" className="text-xl font-semibold">{t("field.fuel.dip.estimate", { litres: Number(estimate.litres) })}</p>;
  }

  return <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{t(estimate.none === "no_table" ? "field.fuel.dip.noTable" : "field.fuel.dip.outOfTable")}</p>;
}

function PhotoStep({ environment, onPhoto, onCancel }: { environment: FormEnvironment; onPhoto: (photo: Photo) => void; onCancel: () => void }) {
  const { t } = useTranslation();
  return (
    <PartBoundary fallback={<p role="alert" className="font-medium text-danger">{t("field.start.partMissing")}</p>}>
      <Suspense fallback={<p>{t("field.start.loading")}</p>}>
        <PhotoCapture camera={environment.camera} take={environment.take} label={t("field.fuel.dip.photo")} onPhoto={onPhoto} onCancel={onCancel} />
      </Suspense>
    </PartBoundary>
  );
}

/**
 * A dip reading of a tank (US-P3-FUEL-01, ADR-0046): the dipstick's centimetres, a photo of it, the tablet's estimate in
 * litres, then a signature. The server reads the litres again from its own table; a dip off the table or a missing
 * table is still signed and flagged there, never refused.
 */
export function FuelDip({ environment, storage, onDone, onCancel }: { environment: FormEnvironment; storage: FuelStorageRow; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const { db, session } = environment;
  const now = environment.now ?? (() => new Date());
  const [cm, setCm] = useState("");
  const [photo, setPhoto] = useState<Photo | null>(null);
  const [step, setStep] = useState<Step>("form");
  const [signing, setSigning] = useState(false);
  const [failed, setFailed] = useState(false);
  const mm = dipMm(cm);
  const estimate = useEstimate(environment, storage.id, mm);
  useEffect(() => { preloadParts(); }, []);

  const sign = async () => {
    const at = now();
    const built = photo === null ? null : dipRecord({ dipId: uuidv7(), storageId: storage.id, dipCm: cm, at, photoSha256: photo.capture.sha256 });
    if (photo === null || built === null || !("record" in built)) {
      setFailed(true);
      return;
    }

    setSigning(true);
    setFailed(false);
    try {
      await signFuel({ db, userId: session.userId, appVersion: environment.appVersion, now: () => at }, {
        command: dipCommand, recordType: dipRecordType, recordId: built.record.dipId, record: { ...built.record }, photos: [photo], receiverId: null,
      });
      onDone();
    } catch {
      setFailed(true);
      setSigning(false);
    }
  };

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <header className="flex flex-wrap items-center gap-3">
        <Button variant="secondary" onClick={onCancel} aria-label={t("field.fuel.dip.cancel")}>
          <ArrowLeft aria-hidden className="size-6 rtl:-scale-x-100" />
        </Button>
        <h1 className="flex-1 text-3xl font-bold">{t("field.fuel.dip.title")}</h1>
        <p className="font-semibold">{t("field.unlock.user", { name: session.name, employeeId: session.employeeId })}</p>
      </header>

      <section aria-label={t("field.fuel.storage")} className="flex flex-col gap-1 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4">
        <p className="font-mono text-2xl font-bold">{storage.code}</p>
        <p className="text-lg">{storage.name}</p>
        <p>{t("field.fuel.capacity", { litres: storage.capacityLitres })}</p>
      </section>

      {step === "capture" && <PhotoStep environment={environment} onPhoto={(taken) => { setPhoto(taken); setStep("form"); }} onCancel={() => { setStep("form"); }} />}

      {step === "form" && (
        <>
          <TextField label={t("field.fuel.dip.value")} description={t("field.fuel.dip.valueHelp")} inputMode="decimal" autoComplete="off"
            value={cm} onChange={(e) => { setCm(e.target.value); }} className="text-2xl" />
          {cm.trim() !== "" && mm === undefined && <p role="alert" className="font-medium text-danger">{t("field.fuel.dip.invalid")}</p>}
          {estimate !== null && <EstimateLine estimate={estimate} />}
          <Button block variant={photo ? "secondary" : "primary"} onClick={() => { setStep("capture"); }} className="min-h-16 text-xl">
            {photo ? <RotateCcw aria-hidden className="size-6" /> : <CameraIcon aria-hidden className="size-6" />}
            {t(photo ? "field.fuel.retakePhoto" : "field.fuel.dip.takePhoto")}
          </Button>
          {photo && <p className="flex items-center gap-2 font-medium text-success"><CircleCheck aria-hidden className="size-5" />{t("field.fuel.dip.photoTaken")}</p>}
          <Button block disabled={mm === undefined || photo === null} onClick={() => { setStep("review"); }} className="min-h-16 text-xl">{t("field.fuel.review")}</Button>
        </>
      )}

      {step === "review" && (
        <>
          <dl className="grid grid-cols-2 gap-1 rounded-xl bg-surface-muted p-4 text-lg">
            <dt>{t("field.fuel.storage")}</dt><dd className="font-semibold">{storage.code}</dd>
            <dt>{t("field.fuel.dip.value")}</dt><dd className="font-semibold">{cm.trim()}</dd>
            {estimate !== null && "litres" in estimate && (
              <>
                <dt>{t("field.fuel.litres")}</dt><dd className="font-semibold">{t("field.fuel.dip.estimate", { litres: Number(estimate.litres) })}</dd>
              </>
            )}
          </dl>
          <p>{t("field.fuel.signer", { name: session.name, at: now() })}</p>
          {failed && <p role="alert" className="font-medium text-danger">{t("field.fuel.dip.failed")}</p>}
          <Button block disabled={signing} onClick={() => { void sign(); }} className="min-h-16 text-xl">{t("field.fuel.dip.sign")}</Button>
          <Button variant="secondary" disabled={signing} onClick={() => { setStep("form"); }}>{t("field.fuel.back")}</Button>
        </>
      )}
    </div>
  );
}
