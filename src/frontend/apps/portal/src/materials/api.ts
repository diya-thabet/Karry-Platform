import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import type { MaterialState, QuantityStateOption, QuantityUnit } from "@karry/ui";
import { useAccess, useApi } from "../app/api";

export type Material = components["schemas"]["MaterialResponse"];
export type MaterialInput = components["schemas"]["MaterialInput"];
export type DensityVersion = components["schemas"]["DensityVersionResponse"];
export type DensityInput = components["schemas"]["DensityInput"];
export type Conversion = components["schemas"]["ConversionResponse"];

export const MaterialsReadPermission = "materials.catalog.read";
export const MaterialsManagePermission = "materials.catalog.manage";

export const materialKinds = ["raw-rock", "product"] as const;
export const materialStates: readonly MaterialState[] = ["bank", "loose", "compacted"];

export const materialsKey = ["materials"] as const;
export const materialKey = (id: string) => ["materials", id] as const;

/** The company's materials; archived ones on request. Nothing is asked without the permission. */
export function useMaterials(includeArchived = false) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...materialsKey, { includeArchived }],
    queryFn: async () => (await api.GET("/api/v1/materials", { params: { query: { includeArchived } } })).data?.items ?? [],
    enabled: can(MaterialsReadPermission),
  });
}

/** Units a material converts between (ADR-0025: volume and mass), as the quantity toggle offers them. */
export function quantityUnits(t: (key: string) => string): QuantityUnit[] {
  return [
    { value: "m3", symbol: "m³", label: t("units.m3"), hasState: true },
    { value: "t", symbol: "t", label: t("units.t") },
    { value: "kg", symbol: "kg", label: t("units.kg") },
    { value: "st", symbol: "st", label: t("units.st") },
  ];
}

export function stateOptions(t: (key: string) => string, states: readonly MaterialState[] = materialStates): QuantityStateOption[] {
  return states.map((state) => ({ value: state, label: t(`units.state.${state}`) }));
}

/** The states a density version knows (a product never in the bench has no bank density). */
export function statesOf(version: DensityVersion | undefined): MaterialState[] {
  return version ? materialStates.filter((state) => version[state] !== null) : [];
}

/** The version valid on a date (YYYY-MM-DD): the last one starting on or before it. */
export function versionOn(material: Material, date: string): DensityVersion | undefined {
  return material.densities.filter((v) => v.effectiveFrom <= date).at(-1);
}
