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

/** What the attendant has given the form: the typed centimetres and the photo of the dipstick. */
interface DipInput { cm: string; photo: Photo | null }

/** Signs the dip into the outbox; false when the form cannot make a record (it cannot reach here: the button waits for it) or the tablet cannot keep it. */
async function signDip(environment: FormEnvironment, storage: FuelStorageRow, input: DipInput): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { photo } = input;
  if (photo === null) {
    return false;
  }

  const built = dipRecord({ dipId: uuidv7(), storageId: storage.id, dipCm: input.cm, at, photoSha256: photo.capture.sha256 });
  if (!("record" in built)) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at }, {
      command: dipCommand, recordType: dipRecordType, recordId: built.record.dipId, record: { ...built.record }, photos: [photo], receiverId: null,
    });
    return true;
  } catch {
    return false;
  }
}

function StorageCard({ storage }: { storage: FuelStorageRow }) {
  const { t } = useTranslation();
  return (
    <section aria-label={t("field.fuel.storage")} className="flex flex-col gap-1 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4">
      <p className="font-mono text-2xl font-bold">{storage.code}</p>
      <p className="text-lg">{storage.name}</p>
      <p>{t("field.fuel.capacity", { litres: storage.capacityLitres })}</p>
    </section>
  );
}

interface FormStepProps {
  input: DipInput;
  mm: number | undefined;
  estimate: Estimate | null;
  onType: (cm: string) => void;
  onCapture: () => void;
  onReview: () => void;
}

function FormStep({ input, mm, estimate, onType, onCapture, onReview }: FormStepProps) {
  const { t } = useTranslation();
  const { cm, photo } = input;
  return (
    <>
      <TextField label={t("field.fuel.dip.value")} description={t("field.fuel.dip.valueHelp")} inputMode="decimal" autoComplete="off"
        value={cm} onChange={(e) => { onType(e.target.value); }} className="text-2xl" />
      {cm.trim() !== "" && mm === undefined && <p role="alert" className="font-medium text-danger">{t("field.fuel.dip.invalid")}</p>}
      {estimate !== null && <EstimateLine estimate={estimate} />}
      <Button block variant={photo ? "secondary" : "primary"} onClick={onCapture} className="min-h-16 text-xl">
        {photo ? <RotateCcw aria-hidden className="size-6" /> : <CameraIcon aria-hidden className="size-6" />}
        {t(photo ? "field.fuel.retakePhoto" : "field.fuel.dip.takePhoto")}
      </Button>
      {photo && <p className="flex items-center gap-2 font-medium text-success"><CircleCheck aria-hidden className="size-5" />{t("field.fuel.dip.photoTaken")}</p>}
      <Button block disabled={mm === undefined || photo === null} onClick={onReview} className="min-h-16 text-xl">{t("field.fuel.review")}</Button>
    </>
  );
}

interface ReviewStepProps {
  storage: FuelStorageRow;
  cm: string;
  estimate: Estimate | null;
  signer: { name: string; at: Date };
  state: { signing: boolean; failed: boolean };
  onSign: () => void;
  onBack: () => void;
}

function ReviewStep({ storage, cm, estimate, signer, state, onSign, onBack }: ReviewStepProps) {
  const { t } = useTranslation();
  return (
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
      <p>{t("field.fuel.signer", { name: signer.name, at: signer.at })}</p>
      {state.failed && <p role="alert" className="font-medium text-danger">{t("field.fuel.dip.failed")}</p>}
      <Button block disabled={state.signing} onClick={onSign} className="min-h-16 text-xl">{t("field.fuel.dip.sign")}</Button>
      <Button variant="secondary" disabled={state.signing} onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}

/**
 * A dip reading of a tank (US-P3-FUEL-01, ADR-0046): the dipstick's centimetres, a photo of it, the tablet's estimate in
 * litres, then a signature. The server reads the litres again from its own table; a dip off the table or a missing
 * table is still signed and flagged there, never refused.
 */
export function FuelDip({ environment, storage, onDone, onCancel }: { environment: FormEnvironment; storage: FuelStorageRow; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const { session } = environment;
  const now = environment.now ?? (() => new Date());
  const [input, setInput] = useState<DipInput>({ cm: "", photo: null });
  const [step, setStep] = useState<Step>("form");
  const [state, setState] = useState({ signing: false, failed: false });
  const mm = dipMm(input.cm);
  const estimate = useEstimate(environment, storage.id, mm);
  useEffect(() => { preloadParts(); }, []);

  const sign = async () => {
    setState({ signing: true, failed: false });
    if (await signDip(environment, storage, input)) {
      onDone();
    } else {
      setState({ signing: false, failed: true });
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
      <StorageCard storage={storage} />
      {step === "capture" && <PhotoStep environment={environment} onPhoto={(photo) => { setInput({ ...input, photo }); setStep("form"); }} onCancel={() => { setStep("form"); }} />}
      {step === "form" && <FormStep input={input} mm={mm} estimate={estimate} onType={(cm) => { setInput({ ...input, cm }); }} onCapture={() => { setStep("capture"); }} onReview={() => { setStep("review"); }} />}
      {step === "review" && (
        <ReviewStep storage={storage} cm={input.cm} estimate={estimate} signer={{ name: session.name, at: now() }} state={state} onSign={() => { void sign(); }} onBack={() => { setStep("form"); }} />
      )}
    </div>
  );
}
