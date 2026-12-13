import { useMutation } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { useApi } from "../app/api";
import type { IntegrityFlag } from "./api";

/** Opens one case about the flags and goes to it; named after their rule, or by their number when rules differ. */
export function useOpenCase() {
  const { t } = useTranslation();
  const api = useApi();
  const navigate = useNavigate();
  const title = (flags: IntegrityFlag[]) => {
    const rules = new Set(flags.map((flag) => flag.rule));
    const [rule] = rules;
    return rules.size === 1 && rule
      ? t(`portal.integrity.rule.${rule}.title`, { defaultValue: rule })
      : t("portal.integrity.case.groupTitle", { count: flags.length });
  };

  return useMutation({
    mutationFn: async (flags: IntegrityFlag[]) => (await api.POST("/api/v1/integrity/cases", {
      body: { title: title(flags), flagIds: flags.map((flag) => flag.id), assignee: null },
    })).data,
    onSuccess: async (file) => {
      if (file) {
        await navigate({ to: "/assets/integrity/cases/$caseId", params: { caseId: file.case.id } });
      }
    },
  });
}
