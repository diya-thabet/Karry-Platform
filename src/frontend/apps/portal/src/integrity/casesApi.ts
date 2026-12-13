import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ApiError, type components } from "@karry/api-client";
import { useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { handlesVersionConflict } from "../app/conflicts";
import { flagsKey, FlagsReadPermission } from "./api";

export type IntegrityCase = components["schemas"]["CaseResponse"];
export type CaseFile = components["schemas"]["CaseFileResponse"];
export type CaseStatus = "open" | "resolved" | "all";

export const CasesManagePermission = "integrity.cases.manage";
export const caseStatuses = ["open", "resolved", "all"] as const;
export const caseResolutions = ["confirmed_loss", "explained", "false_alarm", "data_corrected"] as const;

const casesKey = ["integrity", "cases"] as const;
export const caseKey = (caseId: string) => [...casesKey, caseId] as const;

export function useCases(status: CaseStatus) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...casesKey, { status }],
    queryFn: async () => (await api.GET("/api/v1/integrity/cases", { params: { query: { status } } })).data?.items ?? [],
    enabled: can(FlagsReadPermission),
  });
}

export function useCaseFile(caseId: string) {
  const api = useApi();
  return useQuery({
    queryKey: caseKey(caseId),
    queryFn: async () => (await api.GET("/api/v1/integrity/cases/{caseId}", { params: { path: { caseId } } })).data,
  });
}

/** Who the case may be given to, by name: only for someone who handles cases. */
export function useCaseAssignees(caseId: string) {
  const api = useApi();
  return useQuery({
    queryKey: [...caseKey(caseId), "assignees"],
    queryFn: async () => (await api.GET("/api/v1/integrity/cases/{caseId}/assignees", { params: { path: { caseId } } })).data?.items ?? [],
  });
}

/**
 * One change to a case: shows the file the API answered, refreshes the lists, and on a newer version (409) reads the case
 * again so the next try is made on what is there now.
 */
export function useCaseChange<T>(caseId: string, change: (input: T) => Promise<CaseFile | undefined>, done: string) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return useMutation({
    meta: handlesVersionConflict,
    mutationFn: change,
    onSuccess: async (file) => {
      queryClient.setQueryData(caseKey(caseId), file);
      toast({ status: "ok", title: done });
      await queryClient.invalidateQueries({ queryKey: casesKey, predicate: (query) => typeof query.queryKey[2] === "object" });
      await queryClient.invalidateQueries({ queryKey: flagsKey });
    },
    onError: async (error: unknown) => {
      if (error instanceof ApiError && error.status === 409) {
        toast({ status: "warning", title: t("portal.integrity.case.changed") });
        await queryClient.invalidateQueries({ queryKey: caseKey(caseId) });
      }
    },
  });
}
