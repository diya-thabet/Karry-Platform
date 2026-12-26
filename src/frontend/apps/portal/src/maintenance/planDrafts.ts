import type { Dispatch, SetStateAction } from "react";
import type { Plan, PlanTask } from "./plans";
import type { components } from "@karry/api-client";

type TaskInput = components["schemas"]["MaintenancePlanTaskInput"];

/** A task as it is typed: the amounts are text, the checklist and the kit are one line each. */
export interface TaskDraft {
  id: string;
  name: string;
  use: string;
  unit: "hours" | "km";
  days: string;
  checklist: string;
  kit: string;
  minutes: string;
  replaces: string;
}

export const emptyTask: TaskDraft = { id: "", name: "", use: "", unit: "hours", days: "", checklist: "", kit: "", minutes: "", replaces: "" };

/** "Oil filter x2" → the name and the quantity; without a quantity, one. */
export function kitLine(line: string): { name: string; quantity: number } {
  const found = /^(.*?)\s*[x×]\s*(\d+(?:[.,]\d+)?)$/i.exec(line.trim());
  return found?.[1] ? { name: found[1].trim(), quantity: Number(found[2]?.replace(",", ".")) } : { name: line.trim(), quantity: 1 };
}

export function draftOf(task: PlanTask): TaskDraft {
  return {
    id: task.id,
    name: task.name,
    use: task.interval.use?.toString() ?? "",
    unit: task.interval.unit === "km" ? "km" : "hours",
    days: task.interval.days?.toString() ?? "",
    checklist: task.checklist.join("\n"),
    kit: task.kit.map((line) => `${line.name} x${String(line.quantity)}`).join("\n"),
    minutes: task.estimatedMinutes?.toString() ?? "",
    replaces: task.replaces ?? "",
  };
}

const lines = (text: string) => text.split("\n").map((line) => line.trim()).filter((line) => line !== "");

const amount = (text: string): number | null => {
  const value = Number(text.trim().replace(",", "."));
  return text.trim() !== "" && Number.isFinite(value) && value > 0 ? value : null;
};

/** An amount that may be left empty: undefined when it is, null when it is wrong. */
const optional = (text: string): number | null | undefined => (text.trim() === "" ? undefined : amount(text));

/** Whether the task can be saved: a name, and an interval in use, in days, or both. */
export function isValid(draft: TaskDraft): boolean {
  const [use, days, minutes] = [optional(draft.use), optional(draft.days), optional(draft.minutes)];
  const rightAmounts = use !== null && days !== null && minutes !== null;
  return draft.name.trim() !== "" && rightAmounts && (use !== undefined || days !== undefined);
}

export function inputOf(draft: TaskDraft): TaskInput {
  return {
    ...(draft.id ? { id: draft.id } : {}),
    name: draft.name.trim(),
    interval: { use: amount(draft.use), unit: amount(draft.use) === null ? null : draft.unit, days: amount(draft.days) },
    checklist: lines(draft.checklist),
    kit: lines(draft.kit).map(kitLine),
    estimatedMinutes: amount(draft.minutes),
    replaces: draft.replaces || null,
  };
}

/** What a plan is for, as the editor keeps it while a new plan is made. */
export interface Scope { kind: "type" | "machine"; type: string; machine: string }

/** Whether the plan can be saved: a name, the tasks right, and what it is for once it is new. */
export function canSave({ name, tasks }: PlanDraft, scope: Scope | null): boolean {
  const scoped = scope === null || (scope.kind === "type" ? scope.type !== "" : scope.machine !== "");
  return name.trim() !== "" && tasks.length > 0 && tasks.every(isValid) && scoped;
}

/** A plan as it is typed. */
export interface PlanDraft { name: string; tasks: TaskDraft[] }

export const planDraftOf = (plan: Plan | null): PlanDraft => ({ name: plan?.name ?? "", tasks: plan ? plan.tasks.map(draftOf) : [emptyTask] });

/** The tasks of a plan as they are typed: changed, added and removed one at a time. */
export function taskEdits(setDraft: Dispatch<SetStateAction<PlanDraft>>) {
  const setTasks = (next: (tasks: TaskDraft[]) => TaskDraft[]) => { setDraft((draft) => ({ ...draft, tasks: next(draft.tasks) })); };
  return {
    change: (at: number, part: Partial<TaskDraft>) => { setTasks((current) => current.map((task, i) => (i === at ? { ...task, ...part } : task))); },
    remove: (at: number) => { setTasks((current) => current.filter((_, i) => i !== at)); },
    add: () => { setTasks((current) => [...current, emptyTask]); },
  };
}
