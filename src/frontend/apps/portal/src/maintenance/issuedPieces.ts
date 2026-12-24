import { useQuery } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { WorkOrdersReadPermission, workOrdersKey } from "./workOrders";

/** The pieces with a serial number issued to the work order that are not on the machine yet. */
export function useIssuedPieces(workOrderId: string) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...workOrdersKey, workOrderId, "issued-pieces"],
    queryFn: async () => (await api.GET("/api/v1/maintenance/work-orders/{workOrderId}/issued-pieces", { params: { path: { workOrderId } } })).data?.items ?? [],
    enabled: can(WorkOrdersReadPermission),
  });
}
