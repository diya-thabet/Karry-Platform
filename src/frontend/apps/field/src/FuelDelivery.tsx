import { useEffect, useState } from "react";
import { Camera as CameraIcon, CircleCheck, RotateCcw } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { uuidv7, type FuelStorageRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import type { Photo } from "./camera";
import { EstimateLine, FuelHeader, PhotoStep, StorageCard } from "./FuelParts";
import { amount, deliveryCommand, deliveryRecord, deliveryRecordType, dipMm, limits, type DeliveryForm } from "./fuelRecords";
import { litresBetween, type Estimate } from "./fuelStock";
import { preloadParts } from "./lazyParts";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";
import { useEstimate } from "./useEstimate";

type Step = "form" | "note" | "meter" | "review";

/** What the attendant types: the supplier's note and the two dips (texts, as typed). */
interface Fields { supplier: string; noteNumber: string; orderedLitres: string; deliveredLitres: string; dipBeforeCm: string; dipAfterCm: string; temperatureC: string }

interface Photos { note: Photo | null; meter: Photo | null }

const emptyFields: Fields = { supplier: "", noteNumber: "", orderedLitres: "", deliveredLitres: "", dipBeforeCm: "", dipAfterCm: "", temperatureC: "" };

/** The form the builder reads, with this id and instant; the photos' hashes are those taken (empty while the note photo is missing). */
function formOf(input: { id: string; storage: FuelStorageRow; fields: Fields; photos: Photos; at: Date }): DeliveryForm {
  const { photos } = input;
  return {
    ...input.fields, deliveryId: input.id, storageId: input.storage.id, at: input.at,
    notePhotoSha256: photos.note?.capture.sha256 ?? "", meterPhotoSha256: photos.meter?.capture.sha256 ?? null,
  };
}

/** Signs the delivery into the outbox; false when no record can be made from the form (the button waits for it) or the tablet cannot keep it. */
async function signDelivery(environment: FormEnvironment, storage: FuelStorageRow, input: { fields: Fields; photos: Photos }): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { note, meter } = input.photos;
  const built = deliveryRecord(formOf({ id: uuidv7(), storage, fields: input.fields, photos: input.photos, at }));
  if (note === null || !("record" in built)) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at }, {
      command: deliveryCommand, recordType: deliveryRecordType, recordId: built.record.deliveryId, record: { ...built.record },
      photos: meter === null ? [note] : [note, meter], receiverId: null,
    });
    return true;
  } catch {
    return false;
  }
}

interface FieldsProps { fields: Fields; refused: string | null; onType: (name: keyof Fields, value: string) => void }

/** The error of a field once it holds something the record cannot take (an empty field is not yet an error). */
function useErrorOf({ fields, refused }: Pick<FieldsProps, "fields" | "refused">): (name: keyof Fields) => string | undefined {
  const { t } = useTranslation();
  return (name) => (refused === name && fields[name].trim() !== "" ? t("field.fuel.invalidValue") : undefined);
}

function NoteFields(props: FieldsProps) {
  const { t } = useTranslation();
  const { fields, onType } = props;
  const errorOf = useErrorOf(props);
  return (
    <>
      <TextField label={t("field.fuel.delivery.supplier")} autoComplete="off" value={fields.supplier} error={errorOf("supplier")} onChange={(e) => { onType("supplier", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.delivery.noteNumber")} autoComplete="off" value={fields.noteNumber} error={errorOf("noteNumber")} onChange={(e) => { onType("noteNumber", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.delivery.orderedLitres")} inputMode="decimal" autoComplete="off" value={fields.orderedLitres} error={errorOf("orderedLitres")} onChange={(e) => { onType("orderedLitres", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.delivery.deliveredLitres")} description={t("field.fuel.delivery.deliveredHelp")} inputMode="decimal" autoComplete="off" value={fields.deliveredLitres} error={errorOf("deliveredLitres")} onChange={(e) => { onType("deliveredLitres", e.target.value); }} className="text-xl" />
    </>
  );
}

function DipFields(props: FieldsProps) {
  const { t } = useTranslation();
  const { fields, onType } = props;
  const errorOf = useErrorOf(props);
  return (
    <>
      <TextField label={t("field.fuel.delivery.dipBeforeCm")} description={t("field.fuel.dip.valueHelp")} inputMode="decimal" autoComplete="off" value={fields.dipBeforeCm} error={errorOf("dipBeforeCm")} onChange={(e) => { onType("dipBeforeCm", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.delivery.dipAfterCm")} inputMode="decimal" autoComplete="off" value={fields.dipAfterCm} error={errorOf("dipAfterCm")} onChange={(e) => { onType("dipAfterCm", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.delivery.temperatureC")} inputMode="decimal" autoComplete="off" value={fields.temperatureC} error={errorOf("temperatureC")} onChange={(e) => { onType("temperatureC", e.target.value); }} className="text-xl" />
    </>
  );
}

function PhotoButton({ taken, takeLabel, takenLabel, onClick }: { taken: boolean; takeLabel: string; takenLabel: string; onClick: () => void }) {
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

/** The litres of an estimate, or null while there is none (no dip yet, no table, or off the table). */
const litresOf = (estimate: Estimate | null): string | null => (estimate !== null && "litres" in estimate ? estimate.litres : null);

/** What the two dips say went in, set beside what the note says: litres, to 0.01, each from the table in force. */
function Comparison({ before, after, delivered }: { before: Estimate | null; after: Estimate | null; delivered: string }) {
  const { t } = useTranslation();
  const [low, high] = [litresOf(before), litresOf(after)];
  if (low === null || high === null) {
    return null;
  }

  const note = amount(delivered, { min: 0, max: limits.maxDeliveryLitres });
  if (note === undefined) {
    return null;
  }

  return <p role="status" className="text-lg font-semibold">{t("field.fuel.delivery.variance", { measured: Number(litresBetween(low, high)), note })}</p>;
}

interface FormStepProps extends FieldsProps {
  photos: Photos;
  ready: boolean;
  estimates: { before: Estimate | null; after: Estimate | null };
  onPhoto: (which: "note" | "meter") => void;
  onReview: () => void;
}

function FormStep({ photos, ready, estimates, onPhoto, onReview, ...fieldProps }: FormStepProps) {
  const { t } = useTranslation();
  return (
    <>
      <NoteFields {...fieldProps} />
      <PhotoButton taken={photos.note !== null} takeLabel={t("field.fuel.delivery.takeNotePhoto")} takenLabel={t("field.fuel.delivery.notePhotoTaken")} onClick={() => { onPhoto("note"); }} />
      <DipFields {...fieldProps} />
      {estimates.before !== null && <EstimateLine estimate={estimates.before} />}
      {estimates.after !== null && <EstimateLine estimate={estimates.after} />}
      <Comparison before={estimates.before} after={estimates.after} delivered={fieldProps.fields.deliveredLitres} />
      <PhotoButton taken={photos.meter !== null} takeLabel={t("field.fuel.delivery.takeMeterPhoto")} takenLabel={t("field.fuel.delivery.meterPhotoTaken")} onClick={() => { onPhoto("meter"); }} />
      <Button block disabled={!ready} onClick={onReview} className="min-h-16 text-xl">{t("field.fuel.review")}</Button>
    </>
  );
}

interface ReviewStepProps {
  fields: Fields;
  signer: { name: string; at: Date };
  state: { signing: boolean; failed: boolean };
  onSign: () => void;
  onBack: () => void;
}

function ReviewStep({ fields, signer, state, onSign, onBack }: ReviewStepProps) {
  const { t } = useTranslation();
  return (
    <>
      <dl className="grid grid-cols-2 gap-1 rounded-xl bg-surface-muted p-4 text-lg">
        <dt>{t("field.fuel.delivery.supplier")}</dt><dd className="font-semibold">{fields.supplier.trim()}</dd>
        <dt>{t("field.fuel.delivery.noteNumber")}</dt><dd className="font-semibold">{fields.noteNumber.trim()}</dd>
        <dt>{t("field.fuel.delivery.deliveredLitres")}</dt><dd className="font-semibold">{fields.deliveredLitres.trim()}</dd>
        <dt>{t("field.fuel.delivery.dipBeforeCm")}</dt><dd className="font-semibold">{fields.dipBeforeCm.trim()}</dd>
        <dt>{t("field.fuel.delivery.dipAfterCm")}</dt><dd className="font-semibold">{fields.dipAfterCm.trim()}</dd>
      </dl>
      <p>{t("field.fuel.signer", { name: signer.name, at: signer.at })}</p>
      {state.failed && <p role="alert" className="font-medium text-danger">{t("field.fuel.delivery.failed")}</p>}
      <Button block disabled={state.signing} onClick={onSign} className="min-h-16 text-xl">{t("field.fuel.delivery.sign")}</Button>
      <Button variant="secondary" disabled={state.signing} onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}

/**
 * A delivery received at a tank (US-P3-FUEL-02, ADR-0046): the supplier's note (who, number, litres ordered and
 * delivered) and its photo, the dip before and after and the fuel's temperature if taken, the truck's meter photo if
 * there is one. The tablet reads both dips in litres and sets what really went in beside the note; the server does the
 * same from its own table. A figure that differs is flagged there, never refused.
 */
export function FuelDelivery({ environment, storage, onDone, onCancel }: { environment: FormEnvironment; storage: FuelStorageRow; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const { session } = environment;
  const now = environment.now ?? (() => new Date());
  const [fields, setFields] = useState<Fields>(emptyFields);
  const [photos, setPhotos] = useState<Photos>({ note: null, meter: null });
  const [step, setStep] = useState<Step>("form");
  const [state, setState] = useState({ signing: false, failed: false });
  const before = useEstimate(environment, storage.id, dipMm(fields.dipBeforeCm));
  const after = useEstimate(environment, storage.id, dipMm(fields.dipAfterCm));
  useEffect(() => { preloadParts(); }, []);

  const built = deliveryRecord(formOf({ id: "", storage, fields, photos, at: now() }));
  const refused = "refused" in built ? built.refused : null;
  const sign = async () => {
    setState({ signing: true, failed: false });
    if (await signDelivery(environment, storage, { fields, photos })) {
      onDone();
    } else {
      setState({ signing: false, failed: true });
    }
  };

  const capturing = step === "note" || step === "meter";
  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.fuel.delivery.title")} session={session} back={{ label: t("field.fuel.delivery.cancel"), onBack: onCancel }} />
      <StorageCard storage={storage} />
      {capturing && (
        <PhotoStep environment={environment} label={t(step === "note" ? "field.fuel.delivery.notePhoto" : "field.fuel.delivery.meterPhoto")}
          onPhoto={(photo) => { setPhotos({ ...photos, [step]: photo }); setStep("form"); }} onCancel={() => { setStep("form"); }} />
      )}
      {step === "form" && (
        <FormStep fields={fields} refused={refused} photos={photos} estimates={{ before, after }} ready={refused === null && photos.note !== null}
          onType={(name, value) => { setFields({ ...fields, [name]: value }); }} onPhoto={setStep} onReview={() => { setStep("review"); }} />
      )}
      {step === "review" && <ReviewStep fields={fields} signer={{ name: session.name, at: now() }} state={state} onSign={() => { void sign(); }} onBack={() => { setStep("form"); }} />}
    </div>
  );
}
