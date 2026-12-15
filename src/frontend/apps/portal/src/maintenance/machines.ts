import { useQuery } from "@tanstack/react-query";
import { useApi } from "../app/api";

/** The company's machines, for choosing one. */
export function useMachines() {
  const api = useApi();
  return useQuery({
    queryKey: ["maintenance", "work-orders", "machines"],
    queryFn: async () => (await api.GET("/api/v1/assets", { params: { query: { limit: 200 } } })).data?.items ?? [],
  });
}
