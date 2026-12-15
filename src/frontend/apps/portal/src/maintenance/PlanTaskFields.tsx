import { useTranslation } from "@karry/i18n";
import { Button, SelectField, TextField } from "@karry/ui";
import type { TaskDraft } from "./planDrafts";
import type { PlanTask } from "./plans";

const none = "none";

/** What one task of a plan asks: its name, how often, its checklist, its parts kit and its duration. */
export function PlanTaskFields({ draft, replaceable, change, remove }: { draft: TaskDraft; replaceable: readonly PlanTask[]; change: (part: Partial<TaskDraft>) => void; remove: () => void }) {
  const { t } = useTranslation();
  return (
    <fieldset className="grid gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4 md:grid-cols-2">
      <legend className="px-1 font-medium">{draft.name || t("portal.plans.newTask")}</legend>
      <TextField label={t("portal.plans.taskName")} maxLength={120} value={draft.name} onChange={(event) => { change({ name: event.currentTarget.value }); }} />
      <TextField label={t("portal.plans.minutes")} inputMode="numeric" value={draft.minutes} onChange={(event) => { change({ minutes: event.currentTarget.value }); }} />
      <TextField label={t("portal.plans.everyUse")} inputMode="decimal" value={draft.use} onChange={(event) => { change({ use: event.currentTarget.value }); }} />
      <SelectField label={t("portal.plans.unit")} value={draft.unit} onValueChange={(value) => { change({ unit: value === "km" ? "km" : "hours" }); }}
        options={[{ value: "hours", label: t("portal.plans.unit.hours") }, { value: "km", label: t("portal.plans.unit.km") }]} />
      <TextField label={t("portal.plans.everyDays")} inputMode="numeric" value={draft.days} onChange={(event) => { change({ days: event.currentTarget.value }); }} />
      {replaceable.length > 0 && (
        <SelectField label={t("portal.plans.replaces")} value={draft.replaces || none} onValueChange={(value) => { change({ replaces: value === none ? "" : value }); }}
          options={[{ value: none, label: t("portal.plans.replacesNothing") }, ...replaceable.map((task) => ({ value: task.id, label: task.name }))]} />
      )}
      <label className="flex flex-col gap-2 font-medium">
        {t("portal.plans.checklist")}
        <span className="text-sm font-normal text-text-muted">{t("portal.plans.oneLine")}</span>
        <textarea value={draft.checklist} rows={3} onChange={(event) => { change({ checklist: event.target.value }); }} className="rounded-lg border-[length:var(--karry-border-width)] border-divider bg-surface p-3 font-normal" />
      </label>
      <label className="flex flex-col gap-2 font-medium">
        {t("portal.plans.kit")}
        <span className="text-sm font-normal text-text-muted">{t("portal.plans.kitHelp")}</span>
        <textarea value={draft.kit} rows={3} onChange={(event) => { change({ kit: event.target.value }); }} className="rounded-lg border-[length:var(--karry-border-width)] border-divider bg-surface p-3 font-normal" />
      </label>
      <Button variant="ghost" className="self-start md:col-span-2" onClick={remove}>{t("portal.plans.removeTask")}</Button>
    </fieldset>
  );
}
