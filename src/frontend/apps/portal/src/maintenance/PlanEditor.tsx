import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { canSave, inputOf, useTaskDrafts, type Scope, type TaskDraft } from "./planDrafts";
import { PlanScopeFields } from "./PlanScopeFields";
import { PlanTaskFields } from "./PlanTaskFields";
import { useArchivePlan, useReplaceable, useSavePlan, type Plan, type PlanInput } from "./plans";

const fresh: Scope = { kind: "type", type: "", machine: "" };

/** What is sent: what an existing plan is for stays as it was. */
function bodyOf(name: string, plan: Plan | null, scope: Scope, tasks: readonly TaskDraft[]): PlanInput {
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
  const [name, setName] = useState(plan?.name ?? "");
  const [scope, setScope] = useState<Scope>(fresh);
  const drafts = useTaskDrafts(plan);
  const save = useSavePlan(plan, done);
  const replaceable = useReplaceable(plan, scope);
  const ready = canSave(name, drafts.tasks, plan ? null : scope);

  return (
    <form noValidate aria-label={plan?.name ?? t("portal.plans.new")} className="flex flex-col gap-4" onSubmit={(event) => {
      event.preventDefault();
      if (ready) {
        save.mutate(bodyOf(name, plan, scope, drafts.tasks));
      }
    }}>
      <TextField label={t("portal.plans.name")} maxLength={120} value={name} onChange={(event) => { setName(event.currentTarget.value); }} />
      <PlanFor plan={plan} scope={scope} change={setScope} />
      {drafts.tasks.map((task, at) => (
        <PlanTaskFields key={task.id || at} draft={task} replaceable={replaceable} change={(part) => { drafts.change(at, part); }} remove={() => { drafts.remove(at); }} />
      ))}
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" onClick={drafts.add}>{t("portal.plans.addTask")}</Button>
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
