import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useApi } from "../app/api";

export type Proposals = components["schemas"]["GroupingResponse"];
export type Stop = components["schemas"]["StopResponse"];
export type StopItem = components["schemas"]["StopItemResponse"];
export type AcceptStop = components["schemas"]["AcceptStopInput"];

const stopsKey = ["maintenance", "stops"] as const;

/** The stops proposed from what is due, with the usual tolerance. */
export function useProposals() {
  const api = useApi();
  return useQuery({
    queryKey: stopsKey,
    queryFn: async () => (await api.GET("/api/v1/maintenance/grouping-proposals")).data ?? null,
  });
}

/** Who a stop on the site may be planned for. */
export function useStopMechanics({ siteId }: { siteId: string }) {
  const api = useApi();
  return useQuery({
    queryKey: [...stopsKey, "mechanics", siteId],
    queryFn: async () => (await api.GET("/api/v1/maintenance/grouping-proposals/mechanics", { params: { query: { siteId } } })).data?.people ?? [],
  });
}

export function useAcceptStop(done: () => void) {
  const api = useApi();
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return useMutation({
    mutationFn: async (body: AcceptStop) => (await api.POST("/api/v1/maintenance/grouping-proposals/accept", { body })).data,
    onSuccess: () => {
      toast({ status: "ok", title: t("portal.stops.accepted") });
      done();
    },
    // Refused or not, what is proposed may have changed: a failure part way leaves some work already planned.
    onSettled: async () => { await queryClient.invalidateQueries({ queryKey: ["maintenance"] }); },
  });
}
