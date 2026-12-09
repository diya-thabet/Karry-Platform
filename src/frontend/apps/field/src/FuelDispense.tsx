import { useCallback, useEffect, useState, type ReactNode } from "react";
import { Camera as CameraIcon, CircleCheck, RotateCcw } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { FuelStorageRow, MeterRow, StoredAsset } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import type { Photo } from "./camera";
import { dispenseFormOf, emptyDispenseFields, exceedsTank, readingsGap, signDispense, type DispenseFields, type DispensePhotos } from "./refuelRules";
import { FuelHeader, PhotoStep, StorageCard } from "./FuelParts";
import { dispenseRecord } from "./fuelRecords";
import { preloadParts } from "./lazyParts";
import { MachineFinder } from "./MachineFinder";
import { findMachine } from "./machines";
import { ReceiverStep } from "./ReceiverStep";
import { entryMeter } from "./startRules";
import type { FormEnvironment } from "./StartShift";

type Step = "form" | "review" | "receiver";
type Capture = keyof DispensePhotos;

/** The machine's entry meter, once the tablet has looked it up; null while it has not, or when the machine has none. */
function useMeter(environment: FormEnvironment, machine: StoredAsset | null): MeterRow | null {
  const [meter, setMeter] = useState<MeterRow | null>(null);
  useEffect(() => {
    if (machine === null) {
      return;
    }

    let active = true;
    void environment.db.meters.where("assetId").equals(machine.id).toArray().then((rows) => {
      if (active) {
        setMeter(entryMeter(rows));
      }
    });
    return () => { active = false; };
  }, [environment.db, machine]);
  return machine === null ? null : meter;
}

interface FieldsProps { fields: DispenseFields; refused: string | null; unit: string | null; onType: (name: keyof DispenseFields, value: string) => void }

function DispenseFieldsView({ fields, refused, unit, onType }: FieldsProps) {
  const { t } = useTranslation();
  const errorOf = (name: keyof DispenseFields) => (refused === name && fields[name].trim() !== "" ? t("field.fuel.invalidValue") : undefined);
  return (
    <>
      <TextField label={t("field.fuel.dispense.litres")} inputMode="decimal" autoComplete="off" value={fields.litres} error={errorOf("litres")} onChange={(e) => { onType("litres", e.target.value); }} className="text-2xl" />
      <TextField label={t("field.fuel.dispense.totalizerBefore")} inputMode="decimal" autoComplete="off" value={fields.totalizerBefore} error={errorOf("totalizerBefore")} onChange={(e) => { onType("totalizerBefore", e.target.value); }} className="text-xl" />
      <TextField label={t("field.fuel.dispense.totalizerAfter")} inputMode="decimal" autoComplete="off" value={fields.totalizerAfter} error={errorOf("totalizerAfter")} onChange={(e) => { onType("totalizerAfter", e.target.value); }} className="text-xl" />
      {unit !== null && (
        <TextField label={t("field.fuel.dispense.meterReading", { unit })} description={t("field.fuel.dispense.meterHelp")} inputMode="decimal" autoComplete="off" value={fields.meterReading}
          error={errorOf("meterReading")} onChange={(e) => { onType("meterReading", e.target.value); }} className="text-xl" />
      )}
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

function PhotoButtons({ photos, hasMeter, onPhoto }: { photos: DispensePhotos; hasMeter: boolean; onPhoto: (which: Capture) => void }) {
  const { t } = useTranslation();
  return (
    <>
      <PhotoButton taken={photos.before !== null} takeLabel={t("field.fuel.dispense.takeBeforePhoto")} takenLabel={t("field.fuel.dispense.beforePhotoTaken")} onClick={() => { onPhoto("before"); }} />
      <PhotoButton taken={photos.after !== null} takeLabel={t("field.fuel.dispense.takeAfterPhoto")} takenLabel={t("field.fuel.dispense.afterPhotoTaken")} onClick={() => { onPhoto("after"); }} />
      {hasMeter && <PhotoButton taken={photos.meter !== null} takeLabel={t("field.fuel.dispense.takeMeterPhoto")} takenLabel={t("field.fuel.dispense.meterPhotoTaken")} onClick={() => { onPhoto("meter"); }} />}
    </>
  );
}

/** What is worth a second look before signing: more than the machine's tank takes, or readings that do not add up to the litres. */
function Warnings({ machine, fields }: { machine: StoredAsset; fields: DispenseFields }) {
  const { t } = useTranslation();
  const gap = readingsGap(fields);
  return (
    <>
      {exceedsTank(fields.litres, machine.fuelTankLitres) && (
        <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{t("field.fuel.dispense.overTank", { tank: machine.fuelTankLitres ?? 0 })}</p>
      )}
      {gap !== null && <p role="note" className="rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 font-medium">{t("field.fuel.dispense.readingsDiffer", { gap: Number(gap) })}</p>}
    </>
  );
}

interface FormStepProps extends FieldsProps {
  machine: StoredAsset;
  photos: DispensePhotos;
  ready: boolean;
  onPhoto: (which: Capture) => void;
  onReview: () => void;
}

function FormStep({ machine, photos, ready, onPhoto, onReview, ...fieldProps }: FormStepProps) {
  const { t } = useTranslation();
  return (
    <>
      <DispenseFieldsView {...fieldProps} />
      <Warnings machine={machine} fields={fieldProps.fields} />
      <PhotoButtons photos={photos} hasMeter={fieldProps.unit !== null} onPhoto={onPhoto} />
      <Button block disabled={!ready} onClick={onReview} className="min-h-16 text-xl">{t("field.fuel.dispense.handOver")}</Button>
    </>
  );
}

function Summary({ machine, fields }: { machine: StoredAsset; fields: DispenseFields }): ReactNode {
  const { t } = useTranslation();
  return (
    <dl className="grid grid-cols-2 gap-1 rounded-xl bg-surface-muted p-4 text-lg">
      <dt>{t("field.fuel.dispense.machine")}</dt><dd className="font-semibold">{machine.code} {machine.name}</dd>
      <dt>{t("field.fuel.dispense.litres")}</dt><dd className="font-semibold">{fields.litres.trim()}</dd>
      <dt>{t("field.fuel.dispense.totalizerBefore")}</dt><dd className="font-semibold">{fields.totalizerBefore.trim()}</dd>
      <dt>{t("field.fuel.dispense.totalizerAfter")}</dt><dd className="font-semibold">{fields.totalizerAfter.trim()}</dd>
    </dl>
  );
}

function ReviewStep({ machine, fields, signer, onBack, onNext }: { machine: StoredAsset; fields: DispenseFields; signer: { name: string; at: Date }; onBack: () => void; onNext: () => void }) {
  const { t } = useTranslation();
  return (
    <>
      <Summary machine={machine} fields={fields} />
      <p>{t("field.fuel.signer", { name: signer.name, at: signer.at })}</p>
      <Button block onClick={onNext} className="min-h-16 text-xl">{t("field.fuel.dispense.sign")}</Button>
      <Button variant="secondary" onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}

interface Screen { environment: FormEnvironment; storage: FuelStorageRow; machine: StoredAsset; onDone: () => void; onCancel: () => void }

interface Draft { fields: DispenseFields; photos: DispensePhotos; step: Step; capture: Capture | null }

/** The part of the screen the refuel is at: the camera, the form, the review or the receiver's signature. */
function Steps({ screen, draft, set }: { screen: Screen; draft: Draft; set: (next: Partial<Draft>) => void }) {
  const { t } = useTranslation();
  const { environment, storage, machine } = screen;
  const now = environment.now ?? (() => new Date());
  const meter = useMeter(environment, machine);
  const { fields, photos } = draft;
  const target = { storage, machine, meter };
  const built = dispenseRecord(dispenseFormOf({ id: "", target, fields, photos, at: now() }));
  const refused = "refused" in built ? built.refused : null;
  const receive = async (receiver: { userId: string }) => {
    const saved = await signDispense(environment, { target, fields, photos, receiverId: receiver.userId });
    if (saved) {
      screen.onDone();
    }

    return saved;
  };

  if (draft.capture !== null) {
    const which = draft.capture;
    return <PhotoStep environment={environment} label={t(`field.fuel.dispense.photo.${which}`)} onPhoto={(photo: Photo) => { set({ photos: { ...photos, [which]: photo }, capture: null }); }} onCancel={() => { set({ capture: null }); }} />;
  }

  if (draft.step === "form") {
    return (
      <FormStep machine={machine} fields={fields} refused={refused} unit={meter?.unit ?? null} photos={photos} ready={refused === null && photos.before !== null && photos.after !== null}
        onType={(name, value) => { set({ fields: { ...fields, [name]: value } }); }} onPhoto={(capture) => { set({ capture }); }} onReview={() => { set({ step: "review" }); }} />
    );
  }

  if (draft.step === "review") {
    return <ReviewStep machine={machine} fields={fields} signer={{ name: environment.session.name, at: now() }} onBack={() => { set({ step: "form" }); }} onNext={() => { set({ step: "receiver" }); }} />;
  }

  return <ReceiverStep environment={environment} summary={<Summary machine={machine} fields={fields} />} onReceiver={receive} onBack={() => { set({ step: "review" }); }} />;
}

/** The refuel of a chosen machine: the header, the storage and machine, and the step the refuel is at. */
function RefuelScreen(screen: Screen) {
  const { t } = useTranslation();
  const { environment, storage, machine } = screen;
  const [draft, setDraft] = useState<Draft>({ fields: emptyDispenseFields, photos: { before: null, after: null, meter: null }, step: "form", capture: null });
  useEffect(() => { preloadParts(); }, []);
  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.fuel.dispense.title")} session={environment.session} back={{ label: t("field.fuel.dispense.cancel"), onBack: screen.onCancel }} />
      <StorageCard storage={storage} />
      <p className="font-mono text-xl font-bold">{machine.code} <span className="font-sans font-medium">{machine.name}</span></p>
      <Steps screen={screen} draft={draft} set={(next) => { setDraft({ ...draft, ...next }); }} />
    </div>
  );
}

/**
 * A refuel of a machine from a tank or bowser (US-P3-FUEL-03, ADR-0046, ADR-0052): the machine, the litres, the
 * dispenser's totalizer before and after with their photos, the machine's meter if it has one; the attendant signs, then
 * the receiver signs on the same tablet with their own PIN. A refuel over the machine's tank, or readings that do not add
 * up, are said before signing and flagged on the server, never refused.
 */
export function FuelDispense({ environment, storage, onDone, onCancel }: { environment: FormEnvironment; storage: FuelStorageRow; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const [machine, setMachine] = useState<StoredAsset | null>(null);
  // A stable function: the finder looks the machines up again whenever it changes, and would drop the one chosen.
  const find = useCallback((text: string) => findMachine(environment.db, text), [environment.db]);
  if (machine === null) {
    const { session } = environment;
    return (
      <MachineFinder find={find} scanner={environment.scanner} onBack={onCancel} onChoose={setMachine} title={t("field.fuel.dispense.title")}
        who={t("field.unlock.user", { name: session.name, employeeId: session.employeeId })} />
    );
  }

  return <RefuelScreen environment={environment} storage={storage} machine={machine} onDone={onDone} onCancel={onCancel} />;
}
