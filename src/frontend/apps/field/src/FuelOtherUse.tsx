import { useEffect, useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { FuelStorageRow } from "@karry/offline";
import { Button, TextAreaField, TextField } from "@karry/ui";
import { FuelHeader, PhotoButton, PhotoStep, StorageCard } from "./FuelParts";
import { otherUseKinds, otherUseRecord } from "./fuelRecords";
import { preloadParts } from "./lazyParts";
import { emptyOtherUseFields, otherUseFormOf, signOtherUse, type OtherUseFields, type OtherUsePhotos } from "./otherUseSigning";
import { readingsGap } from "./refuelRules";
import type { FormEnvironment } from "./StartShift";

type Step = "form" | "review";
type Capture = keyof OtherUsePhotos;

interface FieldsProps { fields: OtherUseFields; refused: string | null; onType: (name: keyof OtherUseFields, value: string) => void }

/** The kinds the tablet offers, as radio buttons large enough for gloves. */
function KindChoice({ kind, onChoose }: { kind: string; onChoose: (kind: string) => void }) {
  const { t } = useTranslation();
  const labels: Record<(typeof otherUseKinds)[number], string> = {
    generator: t("field.fuel.otherUse.kind.generator"), "external-vehicle": t("field.fuel.otherUse.kind.externalVehicle"), sale: t("field.fuel.otherUse.kind.sale"),
  };
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="mb-1 font-medium">{t("field.fuel.otherUse.kindLegend")}</legend>
      {otherUseKinds.map((option) => (
        <label key={option} className="flex min-h-14 items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface px-4 text-lg">
          <input type="radio" name="other-use-kind" value={option} checked={kind === option} onChange={() => { onChoose(option); }} className="size-6" />
          {labels[option]}
        </label>
      ))}
    </fieldset>
  );
}

function OtherUseFieldsView({ fields, refused, onType }: FieldsProps) {
  const { t } = useTranslation();
  const errorOf = (name: keyof OtherUseFields) => (refused === name && fields[name].trim() !== "" ? t("field.fuel.invalidValue") : undefined);
  return (
    <>
      <KindChoice kind={fields.kind} onChoose={(kind) => { onType("kind", kind); }} />
      <TextField label={t("field.fuel.otherUse.counterparty")} autoComplete="off" value={fields.counterparty} error={errorOf("counterparty")} onChange={(e) => { onType("counterparty", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.dispense.litres")} inputMode="decimal" autoComplete="off" value={fields.litres} error={errorOf("litres")} onChange={(e) => { onType("litres", e.target.value); }} className="text-2xl" />
      <TextField label={t("field.fuel.dispense.totalizerBefore")} inputMode="decimal" autoComplete="off" value={fields.totalizerBefore} error={errorOf("totalizerBefore")} onChange={(e) => { onType("totalizerBefore", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.dispense.totalizerAfter")} inputMode="decimal" autoComplete="off" value={fields.totalizerAfter} error={errorOf("totalizerAfter")} onChange={(e) => { onType("totalizerAfter", e.target.value); }} className="text-xl" />
      <TextAreaField label={t("field.fuel.otherUse.reason")} description={t("field.fuel.otherUse.reasonHelp")} value={fields.reason} error={errorOf("reason")} maxLength={500} onChange={(e) => { onType("reason", e.target.value); }} />
    </>
  );
}

function ReadingsNote({ fields }: { fields: OtherUseFields }) {
  const { t } = useTranslation();
  const gap = readingsGap({ litres: fields.litres, totalizerBefore: fields.totalizerBefore, totalizerAfter: fields.totalizerAfter, meterReading: "" });
  return gap === null ? null : <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{t("field.fuel.dispense.readingsDiffer", { gap: Number(gap) })}</p>;
}

interface FormStepProps extends FieldsProps {
  photos: OtherUsePhotos;
  ready: boolean;
  onPhoto: (which: Capture) => void;
  onReview: () => void;
}

function FormStep({ photos, ready, onPhoto, onReview, ...fieldProps }: FormStepProps) {
  const { t } = useTranslation();
  return (
    <>
      <p role="note" className="rounded-xl bg-surface-muted p-3 font-medium">{t("field.fuel.otherUse.approval")}</p>
      <OtherUseFieldsView {...fieldProps} />
      <ReadingsNote fields={fieldProps.fields} />
      <PhotoButton taken={photos.before !== null} takeLabel={t("field.fuel.dispense.takeBeforePhoto")} takenLabel={t("field.fuel.dispense.beforePhotoTaken")} onClick={() => { onPhoto("before"); }} />
      <PhotoButton taken={photos.after !== null} takeLabel={t("field.fuel.dispense.takeAfterPhoto")} takenLabel={t("field.fuel.dispense.afterPhotoTaken")} onClick={() => { onPhoto("after"); }} />
      <Button block disabled={!ready} onClick={onReview} className="min-h-16 text-xl">{t("field.fuel.review")}</Button>
    </>
  );
}

function ReviewStep({ fields, signer, state, onSign, onBack }: { fields: OtherUseFields; signer: { name: string; at: Date }; state: { signing: boolean; failed: boolean }; onSign: () => void; onBack: () => void }) {
  const { t } = useTranslation();
  return (
    <>
      <dl className="grid grid-cols-2 gap-1 rounded-xl bg-surface-muted p-4 text-lg">
        <dt>{t("field.fuel.otherUse.kindLegend")}</dt><dd className="font-semibold">{t(`field.fuel.otherUse.kind.${fields.kind === "external-vehicle" ? "externalVehicle" : fields.kind}`)}</dd>
        <dt>{t("field.fuel.otherUse.counterparty")}</dt><dd className="font-semibold">{fields.counterparty.trim()}</dd>
        <dt>{t("field.fuel.dispense.litres")}</dt><dd className="font-semibold">{fields.litres.trim()}</dd>
        <dt>{t("field.fuel.otherUse.reason")}</dt><dd className="font-semibold">{fields.reason.trim()}</dd>
      </dl>
      <p>{t("field.fuel.signer", { name: signer.name, at: signer.at })}</p>
      {state.failed && <p role="alert" className="font-medium text-danger">{t("field.fuel.otherUse.failed")}</p>}
      <Button block disabled={state.signing} onClick={onSign} className="min-h-16 text-xl">{t("field.fuel.otherUse.sign")}</Button>
      <Button variant="secondary" disabled={state.signing} onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}

/**
 * Fuel given to something that is not a machine (US-P3-FUEL-05, ADR-0046): a generator, a vehicle that is not the
 * company's, a sale. It carries who gets it and why, the totalizer before and after with their photos, and waits for a
 * site manager's approval; the tablet says so before signing.
 */
export function FuelOtherUse({ environment, storage, onDone, onCancel }: { environment: FormEnvironment; storage: FuelStorageRow; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const { session } = environment;
  const now = environment.now ?? (() => new Date());
  const [fields, setFields] = useState<OtherUseFields>(emptyOtherUseFields);
  const [photos, setPhotos] = useState<OtherUsePhotos>({ before: null, after: null });
  const [step, setStep] = useState<Step>("form");
  const [capture, setCapture] = useState<Capture | null>(null);
  const [state, setState] = useState({ signing: false, failed: false });
  useEffect(() => { preloadParts(); }, []);

  const built = otherUseRecord(otherUseFormOf({ id: "", storage, fields, photos, at: now() }));
  const refused = "refused" in built ? built.refused : null;
  const sign = async () => {
    setState({ signing: true, failed: false });
    if (await signOtherUse(environment, storage, { fields, photos })) {
      onDone();
    } else {
      setState({ signing: false, failed: true });
    }
  };

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.fuel.otherUse.title")} session={session} back={{ label: t("field.fuel.otherUse.cancel"), onBack: onCancel }} />
      <StorageCard storage={storage} />
      {capture !== null && (
        <PhotoStep environment={environment} label={t(capture === "before" ? "field.fuel.dispense.photo.before" : "field.fuel.dispense.photo.after")}
          onPhoto={(photo) => { setPhotos({ ...photos, [capture]: photo }); setCapture(null); }} onCancel={() => { setCapture(null); }} />
      )}
      {capture === null && step === "form" && (
        <FormStep fields={fields} refused={refused} photos={photos} ready={refused === null && photos.before !== null && photos.after !== null}
          onType={(name, value) => { setFields({ ...fields, [name]: value }); }} onPhoto={setCapture} onReview={() => { setStep("review"); }} />
      )}
      {step === "review" && <ReviewStep fields={fields} signer={{ name: session.name, at: now() }} state={state} onSign={() => { void sign(); }} onBack={() => { setStep("form"); }} />}
    </div>
  );
}
