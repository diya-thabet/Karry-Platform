import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { uuidv7, type WorkOrderRow } from "@karry/offline";
import { Button, Checkbox, TextField } from "@karry/ui";
import type { Photo } from "./camera";
import { FuelHeader, PhotoStep } from "./FuelParts";
import { fieldReportCommand, fieldReportRecord, fieldReportRecordType } from "./maintenanceRecords";
import { signFuel } from "./signFuel";
import type { FormEnvironment } from "./StartShift";

/** What the mechanic has typed for the work since the last report. */
interface Input { done: number[]; hours: string; parts: string; complete: boolean; photo: Photo | null }

/** Signs the report into the outbox; false when the form cannot make a record (the screen marks it) or the tablet cannot keep it. */
async function signReport(environment: FormEnvironment, order: WorkOrderRow, input: Input): Promise<boolean> {
  const at = (environment.now ?? (() => new Date()))();
  const built = fieldReportRecord({
    reportId: uuidv7(), workOrderId: order.id, at, doneTasks: input.done, hours: input.hours, parts: input.parts, complete: input.complete,
    photoAfterSha256: input.photo?.capture.sha256 ?? null,
  });
  if (!("record" in built)) {
    return false;
  }

  try {
    await signFuel({ db: environment.db, userId: environment.session.userId, appVersion: environment.appVersion, now: () => at, role: "mechanic" }, {
      command: fieldReportCommand, recordType: fieldReportRecordType, recordId: built.record.reportId, record: { ...built.record }, photos: input.photo ? [input.photo] : [], receiverId: null,
    });
    return true;
  } catch {
    return false;
  }
}

function Checklist({ order, done, onToggle }: { order: WorkOrderRow; done: readonly number[]; onToggle: (at: number) => void }) {
  const { t } = useTranslation();
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="text-lg font-semibold">{t("field.maintenance.report.tasks")}</legend>
      {order.tasks.map((task, at) => <Checkbox key={`${String(at)}:${task.title}`} label={task.title} checked={done.includes(at)} onChange={() => { onToggle(at); }} />)}
    </fieldset>
  );
}

/**
 * The mechanic's report on a work order (US-P4-MNT-09 AC1, AC3): the lines done, the hours, the parts, an "after" photo and,
 * when the work is finished, the signed completion. It is added to the work order when the tablet syncs; a work order that
 * moved on meanwhile keeps the report with a flag, never loses it.
 */
export function WorkOrderReport({ environment, order, onDone, onCancel }: { environment: FormEnvironment; order: WorkOrderRow; onDone: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const [input, setInput] = useState<Input>({ done: order.tasks.flatMap((task, at) => (task.done ? [at] : [])), hours: "", parts: "", complete: false, photo: null });
  const [capturing, setCapturing] = useState(false);
  const [state, setState] = useState({ signing: false, failed: false });
  const sign = async () => {
    setState({ signing: true, failed: false });
    if (await signReport(environment, order, input)) {
      onDone();
    } else {
      setState({ signing: false, failed: true });
    }
  };

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={`${order.number} · ${order.assetCode}`} session={environment.session} back={{ label: t("field.maintenance.back"), onBack: onCancel }} />
      <p className="text-lg">{order.description}</p>
      {capturing
        ? <PhotoStep environment={environment} label={t("field.maintenance.report.photo")} onPhoto={(photo) => { setInput({ ...input, photo }); setCapturing(false); }} onCancel={() => { setCapturing(false); }} />
        : (
          <>
            <Checklist order={order} done={input.done} onToggle={(at) => { setInput({ ...input, done: input.done.includes(at) ? input.done.filter((d) => d !== at) : [...input.done, at] }); }} />
            <TextField label={t("field.maintenance.report.hours")} inputMode="decimal" autoComplete="off" value={input.hours} onChange={(e) => { setInput({ ...input, hours: e.target.value }); }} className="text-2xl" />
            <label className="flex flex-col gap-2 text-lg font-semibold">
              {t("field.maintenance.report.parts")}
              <span className="text-base font-normal">{t("field.maintenance.report.partsHelp")}</span>
              <textarea rows={3} value={input.parts} onChange={(e) => { setInput({ ...input, parts: e.target.value }); }} className="rounded-lg border-[length:var(--karry-border-width)] border-divider bg-surface p-3 font-normal" />
            </label>
            <Button block variant="secondary" onClick={() => { setCapturing(true); }} className="min-h-16 text-xl">{t(input.photo ? "field.maintenance.retakePhoto" : "field.maintenance.report.takePhoto")}</Button>
            <Checkbox label={t("field.maintenance.report.complete")} checked={input.complete} onChange={(e) => { setInput({ ...input, complete: e.target.checked }); }} />
            {state.failed && <p role="alert" className="font-medium text-danger">{t("field.maintenance.failed")}</p>}
            <Button block disabled={state.signing} onClick={() => { void sign(); }} className="min-h-16 text-xl">{t("field.maintenance.sign")}</Button>
          </>
        )}
    </div>
  );
}
