import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { intlLocale, useTranslation } from "@karry/i18n";
import { useAccess, useApi } from "../app/api";

export type Part = components["schemas"]["ComponentTypeResponse"];
export type Sheet = components["schemas"]["ComponentSheet"];
export type PartInput = components["schemas"]["ComponentInput"];
export type LibraryPart = components["schemas"]["LibraryPart"];
export type Life = components["schemas"]["RatedLife"];

export const MaintenanceReadPermission = "maintenance.catalog.read";
export const MaintenanceManagePermission = "maintenance.catalog.manage";
export const MaintenanceFeature = "maintenance";

export const lifeUnits = ["hours", "km", "days", "tonnes"] as const;
export const categories = ["wear-part", "fluid", "filter", "tyre-track", "structural", "electrical"] as const;
export const criticalities = ["A", "B", "C"] as const;

export const partsKey = ["maintenance", "parts"] as const;
export const partKey = (id: string) => [...partsKey, id] as const;

/** The company's parts; archived ones on request. Nothing is asked without the permission. */
export function useParts(includeArchived = false) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...partsKey, { includeArchived }],
    queryFn: async () => (await api.GET("/api/v1/maintenance/component-types", { params: { query: { includeArchived } } })).data?.items ?? [],
    enabled: can(MaintenanceReadPermission),
  });
}

/** A part's lives and machine types as people read them, in their language. */
export function usePartText() {
  const { t, i18n } = useTranslation();
  const number = new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 });
  return {
    lives: (lives: readonly Life[]) => lives.map((life) => `${number.format(Number(life.amount))} ${t(`portal.maintenance.unit.${life.unit}`)}`).join(" · "),
    machines: (types: readonly string[]) => types.map((type) => t(`portal.assets.type.${type}`, { defaultValue: type })).join(", "),
  };
}
