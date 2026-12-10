import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";

export type Storage = components["schemas"]["StorageResponse"];
export type StorageInput = components["schemas"]["StorageInput"];
export type CalibrationSummary = components["schemas"]["CalibrationSummary"];
export type OpeningStock = components["schemas"]["OpeningStockResponse"];
export type Dip = components["schemas"]["DipResponse"];
export type Delivery = components["schemas"]["DeliveryResponse"];
export type Dispense = components["schemas"]["DispenseResponse"];
export type OtherUse = components["schemas"]["OtherUseResponse"];
export type Reconciliation = components["schemas"]["ReconciliationReport"];
export type ConsumptionLine = components["schemas"]["ConsumptionLine"];
export type ConsumptionReport = components["schemas"]["ConsumptionReport"];

export const StoragesReadPermission = "fuel.storages.read";
export const StoragesManagePermission = "fuel.storages.manage";
export const CalibrationsManagePermission = "fuel.calibrations.manage";
export const StockOpenPermission = "fuel.stock.open";
export const OtherUseApprovePermission = "fuel.other-use.approve";

export const storageKinds = ["tank", "bowser"] as const;
export const fuelProducts = ["diesel", "petrol", "adblue"] as const;

export const storagesKey = ["fuel", "storages"] as const;
export const calibrationsKey = (id: string) => ["fuel", "storages", id, "calibrations"] as const;
export const openingKey = (id: string) => ["fuel", "storages", id, "opening-stock"] as const;
export const movementsKey = (id: string, kind: "dips" | "deliveries" | "dispenses" | "other-uses") => ["fuel", "storages", id, kind] as const;

/** The tanks and bowsers of the person's sites; archived ones on request. */
export function useStorages(includeArchived: boolean) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...storagesKey, { includeArchived }],
    queryFn: async () => (await api.GET("/api/v1/fuel/storages", { params: { query: { includeArchived } } })).data?.items ?? [],
    enabled: can(StoragesReadPermission),
  });
}

export function useStorage(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: [...storagesKey, id],
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}", { params: { path: { storageId: id } } })).data,
  });
}

export function useCalibrations(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: calibrationsKey(id),
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/calibrations", { params: { path: { storageId: id } } })).data?.items ?? [],
  });
}

export function useOpeningStocks(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: openingKey(id),
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/opening-stock", { params: { path: { storageId: id } } })).data?.items ?? [],
  });
}

/** What the tablets signed on the storage, newest first: dips, deliveries, refuels and other uses. */
export function useDips(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: movementsKey(id, "dips"),
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/dips", { params: { path: { storageId: id } } })).data?.items ?? [],
  });
}

export function useDeliveries(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: movementsKey(id, "deliveries"),
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/deliveries", { params: { path: { storageId: id } } })).data?.items ?? [],
  });
}

export function useDispenses(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: movementsKey(id, "dispenses"),
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/dispenses", { params: { path: { storageId: id } } })).data?.items ?? [],
  });
}

export function useOtherUses(id: string) {
  const api = useApi();
  return useQuery({
    queryKey: movementsKey(id, "other-uses"),
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/other-uses", { params: { path: { storageId: id } } })).data?.items ?? [],
  });
}
