import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useApi } from "../app/api";
import { useKeptKey } from "../app/useKeptKey";
import { kpisKey } from "./figures";

export type Downtime = components["schemas"]["DowntimeResponse"];
export type DowntimeInput = components["schemas"]["DowntimeInput"];

export const downtimeCauses = ["mechanical", "electrical", "operational", "weather", "no_material", "planned_maintenance"] as const;

const downtimeKey = (assetId: string) => ["maintenance", "downtime", assetId] as const;

/** A machine's downtime of the last 90 days, the server's default period. */
export function useDowntime(assetId: string) {
  const api = useApi();
  return useQuery({
    queryKey: downtimeKey(assetId),
    queryFn: async () => (await api.GET("/api/v1/maintenance/assets/{assetId}/downtime", { params: { path: { assetId } } })).data?.items ?? [],
  });
}

function useRefreshed(assetId: string, message: string, done?: () => void) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async () => {
    // The figures count what the machine was down: they are asked again with it.
    await queryClient.invalidateQueries({ queryKey: downtimeKey(assetId) });
    await queryClient.invalidateQueries({ queryKey: kpisKey });
    toast({ status: "ok", title: t(message) });
    done?.();
  };
}

export function useRecordDowntime(assetId: string, done: () => void) {
  const api = useApi();
  const key = useKeptKey();
  const onSuccess = useRefreshed(assetId, "portal.downtime.recorded", done);
  return useMutation({
    mutationFn: (body: DowntimeInput) => key.send(body, async (headers) => (await api.POST("/api/v1/maintenance/downtime", { headers, body })).data),
    onSuccess,
  });
}

/** Says when the machine of a stop recorded by hand ran again. */
export function useEndDowntime(downtime: Downtime, done: () => void) {
  const api = useApi();
  const onSuccess = useRefreshed(downtime.assetId, "portal.downtime.ended", done);
  return useMutation({
    mutationFn: async (endedAt: string) =>
      (await api.PUT("/api/v1/maintenance/downtime/{downtimeId}/end", { params: { path: { downtimeId: downtime.id } }, body: { endedAt } })).data,
    onSuccess,
  });
}

export function useCorrectCause(assetId: string) {
  const api = useApi();
  const onSuccess = useRefreshed(assetId, "portal.downtime.corrected");
  return useMutation({
    mutationFn: async ({ id, cause }: { id: string; cause: string }) =>
      (await api.PUT("/api/v1/maintenance/downtime/{downtimeId}/cause", { params: { path: { downtimeId: id } }, body: { cause } })).data,
    onSuccess,
  });
}
