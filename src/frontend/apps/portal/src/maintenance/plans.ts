import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { useKeptKey } from "../app/useKeptKey";
import { useVersionedSave } from "../app/versionedSave";
import { useMachines } from "./machines";
import type { Scope } from "./planDrafts";
import { WorkOrdersReadPermission } from "./workOrders";

export type Plan = components["schemas"]["MaintenancePlanResponse"];
export type PlanTask = components["schemas"]["MaintenancePlanTaskResponse"];
export type PlanInput = components["schemas"]["MaintenancePlanInput"];
export type DueItem = components["schemas"]["DueItemResponse"];
export type DueWindow = components["schemas"]["DueWindowResponse"];

export const PlansManagePermission = "maintenance.plans.manage";
export const SettingsManagePermission = "maintenance.settings.manage";

export const dueStates = ["overdue", "due_soon", "ok", "not_applicable"] as const;

const plansKey = ["maintenance", "plans"] as const;

export function usePlans() {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: plansKey,
    queryFn: async () => (await api.GET("/api/v1/maintenance/plans", { params: { query: {} } })).data?.items ?? [],
    enabled: can(WorkOrdersReadPermission),
  });
}

export function usePlan(planId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...plansKey, planId],
    queryFn: async () => (await api.GET("/api/v1/maintenance/plans/{planId}", { params: { path: { planId } } })).data ?? null,
    enabled: can(WorkOrdersReadPermission),
  });
}

export function useDue() {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...plansKey, "due"],
    queryFn: async () => (await api.GET("/api/v1/maintenance/plans/due")).data?.items ?? [],
    enabled: can(WorkOrdersReadPermission),
  });
}

export function useWindow() {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...plansKey, "window"],
    queryFn: async () => (await api.GET("/api/v1/maintenance/plans/window")).data ?? null,
    enabled: can(WorkOrdersReadPermission),
  });
}

/** Refreshes the plans and what is due, and says what was saved. */
function useSaved(message: string) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async () => {
    await queryClient.invalidateQueries({ queryKey: plansKey });
    toast({ status: "ok", title: t(message) });
  };
}

/** The plan as typed, and the version its form was filled from. */
interface TypedPlan { body: PlanInput; version: string | undefined; accept: (saved: Plan) => void }

/** Makes a plan (no plan given) or changes one, on the version read (H-C1); what a plan is for is set once. */
export function useSavePlan(existing: Plan | null, { body, version, accept }: TypedPlan, done: (plan: Plan) => void) {
  const api = useApi();
  const key = useKeptKey();
  const queryClient = useQueryClient();
  const saved = useSaved("portal.plans.saved");
  const path = { planId: existing?.id ?? "" };
  return useVersionedSave<Plan>({
    send: async (expected) => existing
      ? (await api.PUT("/api/v1/maintenance/plans/{planId}", { params: { path, header: { "If-Match": expected ?? version ?? existing.version } }, body })).data
      : await key.send(body, async (headers) => (await api.POST("/api/v1/maintenance/plans", { headers, body })).data),
    latest: async () => (await api.GET("/api/v1/maintenance/plans/{planId}", { params: { path } })).data,
    accept,
    onReloaded: async () => { await queryClient.invalidateQueries({ queryKey: plansKey }); },
    onSaved: async (plan) => {
      await saved();
      done(plan);
    },
  });
}

export function useArchivePlan(plan: Plan, done: () => void) {
  const api = useApi();
  const saved = useSaved("portal.plans.archived");
  return useMutation({
    mutationFn: async () => (await api.POST("/api/v1/maintenance/plans/{planId}/archive", { params: { path: { planId: plan.id } } })).data,
    onSuccess: async () => {
      await saved();
      done();
    },
  });
}

/** The planner says when a task was last done on a machine. */
export function useSetBaseline(item: DueItem, done: () => void) {
  const api = useApi();
  const saved = useSaved("portal.plans.baselineSaved");
  return useMutation({
    mutationFn: async (since: string) =>
      await api.PUT("/api/v1/maintenance/plans/{planId}/baselines", { params: { path: { planId: item.planId } }, body: { taskId: item.taskId, assetId: item.assetId, since } }),
    onSuccess: async () => {
      await saved();
      done();
    },
  });
}

export function useSaveWindow() {
  const api = useApi();
  const saved = useSaved("portal.plans.windowSaved");
  return useMutation({
    mutationFn: async (body: DueWindow) => (await api.PUT("/api/v1/maintenance/plans/window", { body })).data,
    onSuccess: saved,
  });
}

const forMachine = (plan: Plan | null, scope: Scope) => (plan ? plan.assetId != null : scope.kind === "machine");

/** Whether a plan of a type counts for the machine: its type, or any type while the machine is not chosen. */
const ofType = (other: Plan, type: string | undefined) => other.assetType != null && (type === undefined || other.assetType === type);

/**
 * The tasks a machine's own task may replace (decision 9 of the P4.6 plan): those of the plans for its type. Only on a
 * plan for one machine; a new plan takes the type of the machine chosen.
 */
export function useReplaceable(plan: Plan | null, scope: Scope): PlanTask[] {
  const machines = useMachines();
  const plans = usePlans();
  const type = plan ? undefined : machines.data?.find((asset) => asset.id === scope.machine)?.type;
  return forMachine(plan, scope) ? (plans.data ?? []).filter((other) => ofType(other, type)).flatMap((other) => other.tasks) : [];
}
