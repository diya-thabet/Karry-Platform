import { useState } from "react";
import { Camera as CameraIcon, CircleCheck, RotateCcw } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { searchAssets, uuidv7, type StoredAsset } from "@karry/offline";
import { Button, Checkbox, TextField } from "@karry/ui";
import type { Photo } from "./camera";
import { FuelHeader, PhotoStep } from "./FuelParts";
import { breakdownCommand, breakdownRecord, breakdownRecordType } from "./maintenanceRecords";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";

/** What the operator has given the form. */
interface Input { machine: StoredAsset | null; description: string; stopped: boolean; photo: Photo | null }

const empty: Input = { machine: null, description: "", stopped: true, photo: null };

/** Signs the breakdown into the outbox; false when the form cannot make a record or the tablet cannot keep it. */
async function signBreakdown(environment: FormEnvironment, input: Input): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const { machine, photo } = input;
  if (machine === null || photo === null) {
    return false;
  }

  const built = breakdownRecord({
    breakdownId: uuidv7(), assetId: machine.id, description: input.description, machineStopped: input.stopped, at, photoSha256: photo.capture.sha256,
  });
  if (!("record" in built)) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at, role: "operator" }, {
      command: breakdownCommand, recordType: breakdownRecordType, recordId: built.record.breakdownId, record: { ...built.record }, photos: [photo], receiverId: null,
    });
    return true;
  } catch {
    return false;
  }
}

/** The machines that match what is typed, read from the tablet; the one chosen is shown instead. */
function MachinePicker({ db, machine, onChoose }: { db: FormEnvironment["db"]; machine: StoredAsset | null; onChoose: (machine: StoredAsset | null) => void }) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const [found, setFound] = useState<StoredAsset[]>([]);
  if (machine !== null) {
    return (
      <div className="flex items-center gap-3 rounded-xl bg-surface-muted p-4">
        <p className="flex-1 text-xl"><span className="font-mono font-bold">{machine.code}</span> {machine.name}</p>
        <Button variant="secondary" onClick={() => { onChoose(null); }}>{t("field.maintenance.breakdown.change")}</Button>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-3">
      <TextField label={t("field.maintenance.breakdown.machine")} autoComplete="off" value={text} className="text-2xl"
        onChange={(e) => { setText(e.target.value); void searchAssets(db, e.target.value, 6).then(setFound); }} />
      {found.map((asset) => (
        <Button key={asset.id} block variant="secondary" onClick={() => { onChoose(asset); }} className="min-h-16 justify-start text-xl">
          <span className="font-mono font-bold">{asset.code}</span> {asset.name}
        </Button>
      ))}
    </div>
  );
}

function PhotoButton({ photo, onCapture }: { photo: Photo | null; onCapture: () => void }) {
  const { t } = useTranslation();
  return (
    <>
      <Button block variant={photo ? "secondary" : "primary"} onClick={onCapture} className="min-h-16 text-xl">
        {photo ? <RotateCcw aria-hidden className="size-6" /> : <CameraIcon aria-hidden className="size-6" />}
        {t(photo ? "field.maintenance.retakePhoto" : "field.maintenance.takePhoto")}
      </Button>
      {photo && <p className="flex items-center gap-2 font-medium text-success"><CircleCheck aria-hidden className="size-5" />{t("field.maintenance.photoTaken")}</p>}
    </>
  );
}

/**
 * A breakdown reported from the tablet (US-P4-MNT-08 AC3): the machine, what is wrong, whether it stopped, a photo, then a
 * signature. It reaches the planners as a work order to approve; the server keeps it whatever the network does.
 */
export function BreakdownReport({ environment, onDone, onCancel }: { environment: FormEnvironment; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const [input, setInput] = useState<Input>(empty);
  const [capturing, setCapturing] = useState(false);
  const [state, setState] = useState({ signing: false, failed: false });
  const ready = input.machine !== null && input.description.trim() !== "" && input.photo !== null;
  const sign = async () => {
    setState({ signing: true, failed: false });
    if (await signBreakdown(environment, input)) {
      onDone();
    } else {
      setState({ signing: false, failed: true });
    }
  };

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.maintenance.breakdown.title")} session={environment.session} back={{ label: t("field.maintenance.back"), onBack: onCancel }} />
      {capturing
        ? <PhotoStep environment={environment} label={t("field.maintenance.breakdown.photo")} onPhoto={(photo) => { setInput({ ...input, photo }); setCapturing(false); }} onCancel={() => { setCapturing(false); }} />
        : (
          <>
            <MachinePicker db={environment.db} machine={input.machine} onChoose={(machine) => { setInput({ ...input, machine }); }} />
            <TextField label={t("field.maintenance.breakdown.description")} value={input.description} maxLength={1000} onChange={(e) => { setInput({ ...input, description: e.target.value }); }} className="text-xl" />
            <Checkbox label={t("field.maintenance.breakdown.stopped")} checked={input.stopped} onChange={(e) => { setInput({ ...input, stopped: e.target.checked }); }} />
            <PhotoButton photo={input.photo} onCapture={() => { setCapturing(true); }} />
            {state.failed && <p role="alert" className="font-medium text-danger">{t("field.maintenance.failed")}</p>}
            <Button block disabled={!ready || state.signing} onClick={() => { void sign(); }} className="min-h-16 text-xl">{t("field.maintenance.sign")}</Button>
          </>
        )}
    </div>
  );
}
