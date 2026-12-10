import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useApi } from "../app/api";

export type FuelPrice = components["schemas"]["FuelPriceResponse"];

export const PricesManagePermission = "fuel.prices.manage";

export const pricesKey = ["fuel", "prices"] as const;

/** The company's fuel prices, the latest month first (ADR-0053 §3). */
export function useFuelPrices() {
  const api = useApi();
  return useQuery({ queryKey: pricesKey, queryFn: async () => (await api.GET("/api/v1/fuel/prices")).data?.items ?? [] });
}
