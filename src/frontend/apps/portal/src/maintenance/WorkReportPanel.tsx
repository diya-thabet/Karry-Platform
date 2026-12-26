import { useTranslation } from "@karry/i18n";
import { Button, Checkbox } from "@karry/ui";
import { useAccess } from "../app/api";
import { useRecordDraft } from "../app/recordDraft";
import { VersionConflict } from "../app/VersionConflict";
import { LabourRows, type LabourRow } from "./WorkLabourRows";
import { PartRows, type PartRow } from "./WorkPartRows";
import { useMechanics, WorkOrdersWorkPermission, type WorkOrder } from "./workOrders";
import { amountText, useSaveReport, type WorkReportInput } from "./workReports";

/** The report as it stands on the work order, ready to be edited. */
function draftOf(order: WorkOrder) {
  return {
    done: order.tasks.flatMap((task, at) => (task.done ? [at] : [])),
    labour: order.labour.map((line): LabourRow => ({ mechanic: line.mechanic, hours: String(line.hours) })),
    parts: order.parts.map((line): PartRow => ({ name: line.name, quantity: String(line.quantity) })),
  };
}

/**
 * What was done on a work order in progress (US-P4-MNT-08 AC2): the checklist, the hours of each mechanic and the parts
 * used. Anyone who may work sees it; the server refuses it to a mechanic the work is not planned for.
 */
export function WorkReportPanel({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  if (order.status !== "in_progress" || !can(WorkOrdersWorkPermission)) {
    return null;
  }

  return (
    <section aria-label={t("portal.workOrders.report")} className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">{t("portal.workOrders.report")}</h2>
      <ReportForm order={order} />
    </section>
  );
}

type Draft = ReturnType<typeof draftOf>;
type Edit = (change: (draft: Draft) => Draft) => void;

/** A positive amount as typed, or null. */
const positive = (text: string) => { const value = amountText(text); return value !== null && value > 0 ? value : null; };

/** The amounts as typed, and the report they make when each line is right; null while one is wrong. */
function reportOf(draft: Draft) {
  const hours = draft.labour.map((row) => positive(row.hours));
  const quantities = draft.parts.map((row) => positive(row.quantity));
  const valid = !hours.includes(null) && !quantities.includes(null) && draft.parts.every((row) => row.name.trim() !== "");
  const body: WorkReportInput | null = valid ? {
    doneTasks: draft.done,
    labour: draft.labour.map((row, at) => ({ mechanic: row.mechanic, hours: hours[at] ?? 0 })),
    parts: draft.parts.map((row, at) => ({ name: row.name.trim(), quantity: quantities[at] ?? 0 })),
  } : null;
  return { hours, quantities, body };
}

function ReportForm({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  const mechanics = useMechanics(order.id);
  const { draft, setDraft, version, accept } = useRecordDraft(order, (record) => draftOf(record ?? order));
  const { hours, quantities, body } = reportOf(draft);
  const { save, conflict, keepMine, showTheirs } = useSaveReport(order, { body, version, accept });
  const planned = (order.plan?.mechanics ?? []).map((subject) => ({ value: subject, label: (mechanics.data?.planned ?? []).find((p) => p.subject === subject)?.name ?? subject }));

  return (
    <form noValidate aria-label={t("portal.workOrders.report")} className="flex flex-col gap-4" onSubmit={(event) => {
      event.preventDefault();
      if (body) {
        save.mutate(undefined);
      }
    }}>
      <TaskChecks order={order} done={draft.done} edit={setDraft} />
      <LabourRows rows={draft.labour} hours={hours} planned={planned} onRows={(labour) => { setDraft((d) => ({ ...d, labour })); }} />
      <PartRows rows={draft.parts} quantities={quantities} onRows={(parts) => { setDraft((d) => ({ ...d, parts })); }} />
      {conflict && <VersionConflict onKeepMine={() => void keepMine()} onShowTheirs={() => void showTheirs()} busy={save.isPending || body === null} />}
      <Button type="submit" className="self-start" loading={save.isPending} disabled={body === null}>{t("portal.workOrders.saveReport")}</Button>
    </form>
  );
}

function TaskChecks({ order, done, edit }: { order: WorkOrder; done: number[]; edit: Edit }) {
  const { t } = useTranslation();
  const toggle = (at: number, on: boolean) => { edit((d) => ({ ...d, done: on ? [...d.done, at] : d.done.filter((i) => i !== at) })); };
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="font-medium">{t("portal.workOrders.tasks")}</legend>
      {order.tasks.map((task, at) => (
        <Checkbox key={`${String(at)}-${task.title}`} label={task.title} checked={done.includes(at)} onChange={(event) => { toggle(at, event.currentTarget.checked); }} />
      ))}
    </fieldset>
  );
}
