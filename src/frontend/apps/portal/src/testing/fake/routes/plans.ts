import type { components } from "@karry/api-client";
import { json, on, problem, stale, testId, versioned, type Route } from "../http";
import { servicePlan } from "../factories";
import type { FakeState } from "../state";

const plansPath = /^\/api\/v1\/maintenance\/plans$/;
const duePath = /^\/api\/v1\/maintenance\/plans\/due$/;
const windowPath = /^\/api\/v1\/maintenance\/plans\/window$/;
const planPath = /^\/api\/v1\/maintenance\/plans\/([^/]+)$/;
const archivePath = /^\/api\/v1\/maintenance\/plans\/([^/]+)\/archive$/;
const baselinesPath = /^\/api\/v1\/maintenance\/plans\/([^/]+)\/baselines$/;

type PlanInput = components["schemas"]["MaintenancePlanInput"];

/** The plan a person typed, as the server answers it: every task has an id. */
function made(s: FakeState, input: PlanInput, id: string) {
  return servicePlan({
    id,
    name: input.name ?? "",
    assetType: input.assetType ?? null,
    assetId: input.assetId ?? null,
    tasks: (input.tasks ?? []).map((task, i) => ({
      id: task.id ?? testId(10, s.plans.length * 10 + i + 1),
      name: task.name ?? "",
      interval: { use: task.interval?.use ?? null, unit: task.interval?.unit ?? null, days: task.interval?.days ?? null },
      checklist: task.checklist ?? [],
      kit: (task.kit ?? []).map((line) => ({ name: line.name, quantity: line.quantity })),
      estimatedMinutes: task.estimatedMinutes ?? null,
      replaces: task.replaces ?? null,
    })),
  });
}

/** Service plans and what is due (US-P4-MNT-07). */
export function planRoutes(s: FakeState): Route[] {
  const list = on("GET", plansPath, () => json(200, { items: s.plans.filter((p) => !p.archived) }));
  const due = on("GET", duePath, () => json(200, { items: s.due }));
  const window = on("GET", windowPath, () => json(200, s.dueWindow));
  const setWindow = on("PUT", windowPath, ({ body }) => {
    s.dueWindow = body as typeof s.dueWindow;
    return json(200, s.dueWindow);
  });
  const create = on("POST", plansPath, ({ body }) => {
    const plan = made(s, body as PlanInput, testId(11, s.plans.length + 1));
    s.plans.push(plan);
    return json(201, plan);
  });
  const one = on("GET", planPath, (_, [id]) => {
    const found = s.plans.find((p) => p.id === id);
    return found ? json(200, found) : problem(404, "maintenance.plan_not_found");
  });
  const plans = versioned(s.plans, "maintenance.plan_not_found");
  const change = on("PUT", planPath, ({ body, ifMatch }, [id = ""]) => plans.with(id, (found, save) =>
    stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...made(s, body as PlanInput, id), version: found.version })));
  const archive = on("POST", archivePath, (_, [id]) => {
    const found = s.plans.find((p) => p.id === id);
    if (!found) {
      return problem(404, "maintenance.plan_not_found");
    }

    found.archived = true;
    return json(200, found);
  });
  const baseline = on("PUT", baselinesPath, ({ body }) => {
    const input = body as components["schemas"]["BaselineInput"];
    const item = s.due.find((d) => d.taskId === input.taskId && d.assetId === input.assetId);
    if (item) {
      item.since = input.since;
    }

    return json(200, item ?? {});
  });

  return [due, window, setWindow, baseline, archive, list, create, one, change];
}
