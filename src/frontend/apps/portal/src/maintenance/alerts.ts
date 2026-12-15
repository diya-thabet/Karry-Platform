import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { saveFile } from "../imports/api";

export type Alert = components["schemas"]["AlertResponse"];

export const AlertsReadPermission = "maintenance.alerts.read";
export const AlertsManagePermission = "maintenance.alerts.manage";
export const MaintenanceSettingsPermission = "maintenance.settings.manage";

export type AlertAction = "acknowledge" | "order" | "receive" | "close" | "dismiss";

/** What can be done next, by the alert's state. */
const nextActions: Partial<Record<string, readonly AlertAction[]>> = {
  open: ["acknowledge", "order", "dismiss"],
  acknowledged: ["order", "dismiss"],
  ordered: ["receive", "dismiss"],
  received: ["close"],
};

export const actionsOf = (alert: Alert): readonly AlertAction[] => nextActions[alert.status] ?? [];

/** The date to order by has passed with nothing ordered and nothing on the shelf. */
export function late(alert: Alert, today: string): boolean {
  return (alert.status === "open" || alert.status === "acknowledged") && !alert.inStock && alert.figures.orderBy < today;
}

const alertsKey = ["maintenance", "alerts"] as const;
const bufferKey = ["maintenance", "settings"] as const;

export function useAlerts(includeFinished: boolean) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...alertsKey, { includeFinished }],
    queryFn: async () => (await api.GET("/api/v1/maintenance/alerts", { params: { query: { includeFinished } } })).data?.items ?? [],
    enabled: can(AlertsReadPermission),
  });
}

/** Refreshes the alerts and says what was done. */
function useRefreshed(message: string, done?: () => void) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async () => {
    await queryClient.invalidateQueries({ queryKey: alertsKey });
    toast({ status: "ok", title: t(message) });
    done?.();
  };
}

export function useAlertAction(alert: Alert, done?: () => void) {
  const api = useApi();
  const onSuccess = useRefreshed("portal.alerts.updated", done);
  return useMutation({
    mutationFn: async (body: components["schemas"]["AlertActionInput"]) =>
      (await api.POST("/api/v1/maintenance/alerts/{alertId}/actions", { params: { path: { alertId: alert.id } }, body })).data,
    onSuccess,
  });
}

export function useInStock(alert: Alert) {
  const api = useApi();
  const onSuccess = useRefreshed("portal.alerts.updated");
  return useMutation({
    mutationFn: async (inStock: boolean) =>
      (await api.PUT("/api/v1/maintenance/alerts/{alertId}/stock", { params: { path: { alertId: alert.id } }, body: { inStock } })).data,
    onSuccess,
  });
}

/** The company's margin of days before a part is needed; null until it is known. */
export function useBuffer() {
  const api = useApi();
  const { can } = useAccess();
  const query = useQuery({
    queryKey: bufferKey,
    queryFn: async () => (await api.GET("/api/v1/maintenance/settings", {})).data ?? null,
    enabled: can(AlertsReadPermission),
  });
  return query.data ? Number(query.data.bufferDays) : null;
}

export function useSaveBuffer() {
  const api = useApi();
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return useMutation({
    mutationFn: async (bufferDays: number) => (await api.PUT("/api/v1/maintenance/settings", { body: { bufferDays } })).data,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: bufferKey });
      toast({ status: "ok", title: t("portal.alerts.bufferSaved") });
    },
  });
}

/** The chosen alerts as an Excel file for the company's purchasing (MNT-13). */
export function usePurchaseRequest() {
  const api = useApi();
  const { i18n } = useTranslation();
  return useMutation({
    mutationFn: async (alertId: string[]) => (await api.GET("/api/v1/maintenance/alerts/purchase-request", {
      params: { query: { alertId, language: i18n.language.startsWith("en") ? "en" : "fr" } },
      parseAs: "blob",
    })).data,
    onSuccess: (blob) => { if (blob) saveFile(blob, "purchase-request.xlsx"); },
  });
}
