import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";

export type Storage = components["schemas"]["StorageResponse"];
export type StorageInput = components["schemas"]["StorageInput"];
export type CalibrationSummary = components["schemas"]["CalibrationSummary"];
export type OpeningStock = components["schemas"]["OpeningStockResponse"];

export const StoragesReadPermission = "fuel.storages.read";
export const StoragesManagePermission = "fuel.storages.manage";
export const CalibrationsManagePermission = "fuel.calibrations.manage";
export const StockOpenPermission = "fuel.stock.open";

export const storageKinds = ["tank", "bowser"] as const;
export const fuelProducts = ["diesel", "petrol", "adblue"] as const;

export const storagesKey = ["fuel", "storages"] as const;
export const calibrationsKey = (id: string) => ["fuel", "storages", id, "calibrations"] as const;
export const openingKey = (id: string) => ["fuel", "storages", id, "opening-stock"] as const;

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
