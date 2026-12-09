import { useEffect, useState } from "react";
import { Camera as CameraIcon, CircleCheck, RotateCcw } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { uuidv7, type FuelStorageRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import type { Photo } from "./camera";
import { dipCommand, dipMm, dipRecord, dipRecordType } from "./fuelRecords";
import { EstimateLine, FuelHeader, PhotoStep, StorageCard } from "./FuelParts";
import type { Estimate } from "./fuelStock";
import { preloadParts } from "./lazyParts";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";
import { useEstimate } from "./useEstimate";

type Step = "form" | "capture" | "review";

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
      <FuelHeader title={t("field.fuel.dip.title")} session={session} back={{ label: t("field.fuel.dip.cancel"), onBack: onCancel }} />
      <StorageCard storage={storage} />
      {step === "capture" && <PhotoStep environment={environment} label={t("field.fuel.dip.photo")} onPhoto={(photo) => { setInput({ ...input, photo }); setStep("form"); }} onCancel={() => { setStep("form"); }} />}
      {step === "form" && <FormStep input={input} mm={mm} estimate={estimate} onType={(cm) => { setInput({ ...input, cm }); }} onCapture={() => { setStep("capture"); }} onReview={() => { setStep("review"); }} />}
      {step === "review" && (
        <ReviewStep storage={storage} cm={input.cm} estimate={estimate} signer={{ name: session.name, at: now() }} state={state} onSign={() => { void sign(); }} onBack={() => { setStep("form"); }} />
      )}
    </div>
  );
}
