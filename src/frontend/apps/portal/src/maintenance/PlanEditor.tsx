import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { useRecordDraft } from "../app/recordDraft";
import { VersionConflict } from "../app/VersionConflict";
import { canSave, inputOf, planDraftOf, taskEdits, type PlanDraft, type Scope } from "./planDrafts";
import { PlanScopeFields } from "./PlanScopeFields";
import { PlanTaskFields } from "./PlanTaskFields";
import { useArchivePlan, useReplaceable, useSavePlan, type Plan, type PlanInput } from "./plans";

const fresh: Scope = { kind: "type", type: "", machine: "" };

/** What is sent: what an existing plan is for stays as it was. */
function bodyOf({ name, tasks }: PlanDraft, plan: Plan | null, scope: Scope): PlanInput {
  return {
    name: name.trim(),
    assetType: plan ? (plan.assetType ?? null) : scope.kind === "type" ? scope.type : null,
    assetId: plan ? (plan.assetId ?? null) : scope.kind === "machine" ? scope.machine : null,
    tasks: tasks.map(inputOf),
  };
}

/** What the plan is for: chosen while it is new, told once it exists. */
function PlanFor({ plan, scope, change }: { plan: Plan | null; scope: Scope; change: (scope: Scope) => void }) {
  const { t } = useTranslation();
  return plan ? <p className="text-sm text-text-muted">{plan.assetType ?? t("portal.plans.oneMachine")}</p> : <PlanScopeFields scope={scope} change={change} />;
}

/** Makes a plan or changes one: its name, what it is for (set once), and its tasks (US-P4-MNT-07 AC1). */
export function PlanEditor({ plan, done }: { plan: Plan | null; done: (plan: Plan | null) => void }) {
  const { t } = useTranslation();
  const { draft, setDraft, version, accept } = useRecordDraft(plan, planDraftOf);
  const [scope, setScope] = useState<Scope>(fresh);
  const edits = taskEdits(setDraft);
  const { save, conflict, keepMine, showTheirs } = useSavePlan(plan, { body: bodyOf(draft, plan, scope), version, accept }, done);
  const replaceable = useReplaceable(plan, scope);
  const ready = canSave(draft, plan ? null : scope);

  return (
    <form noValidate aria-label={plan?.name ?? t("portal.plans.new")} className="flex flex-col gap-4" onSubmit={(event) => {
      event.preventDefault();
      if (ready) {
        save.mutate(undefined);
      }
    }}>
      <TextField label={t("portal.plans.name")} maxLength={120} value={draft.name} onChange={(event) => { const name = event.currentTarget.value; setDraft((current) => ({ ...current, name })); }} />
      <PlanFor plan={plan} scope={scope} change={setScope} />
      {draft.tasks.map((task, at) => (
        <PlanTaskFields key={task.id || at} draft={task} replaceable={replaceable} change={(part) => { edits.change(at, part); }} remove={() => { edits.remove(at); }} />
      ))}
      {conflict && <VersionConflict onKeepMine={() => void keepMine()} onShowTheirs={() => void showTheirs()} busy={save.isPending || !ready} />}
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" onClick={edits.add}>{t("portal.plans.addTask")}</Button>
        <Button type="submit" loading={save.isPending} disabled={!ready}>{t("portal.plans.save")}</Button>
        {plan && !plan.archived && <Archive plan={plan} done={() => { done(null); }} />}
      </div>
    </form>
  );
}

function Archive({ plan, done }: { plan: Plan; done: () => void }) {
  const { t } = useTranslation();
  const archive = useArchivePlan(plan, done);
  return <Button variant="ghost" loading={archive.isPending} onClick={() => { archive.mutate(); }}>{t("portal.plans.archive")}</Button>;
}
