import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useAccess, useApi } from "../app/api";

export type NumberingSettings = components["schemas"]["NumberingSettingsResponse"];
export type NumberBlock = components["schemas"]["NumberBlockResponse"];

/** The company's ticket numbering (ADR-0043): the policy, the stored tare, the blocks; privileged (a recent sign-in to change). */
export const NumberingManagePermission = "weighbridge.numbering.manage";

/** What a desk with no number left may do: wait for the network, or give a provisional number replaced once online. */
export const numberingPolicies = ["online_only", "provisional_allowed"] as const;

export const numberingKey = ["weighbridge", "numbering"] as const;
export const blocksKey = ["weighbridge", "number-blocks"] as const;

/** The company's numbering setting, with the version a change is made on (If-Match). */
export function useNumbering() {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: numberingKey,
    queryFn: async () => (await api.GET("/api/v1/weighbridge/numbering")).data ?? null,
    enabled: can(NumberingManagePermission),
  });
}

/** The blocks of numbers of the company's desks, newest first; used and voided ones on request. */
export function useNumberBlocks(includeClosed: boolean) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...blocksKey, { includeClosed }],
    queryFn: async () => (await api.GET("/api/v1/weighbridge/number-blocks", { params: { query: { includeClosed } } })).data?.items ?? [],
    enabled: can(NumberingManagePermission),
  });
}

/** What changes between the setting and the form: each change is its own call, the second on the first's new version. */
export function numberingChanges(held: NumberingSettings, draft: { policy: string; storedTareAllowed: boolean }) {
  return {
    policy: draft.policy === held.policy ? null : draft.policy,
    storedTare: draft.storedTareAllowed === held.storedTareAllowed ? null : draft.storedTareAllowed,
  };
}
