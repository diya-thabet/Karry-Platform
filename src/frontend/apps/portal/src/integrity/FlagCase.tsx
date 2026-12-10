import { useMutation } from "@tanstack/react-query";
import { Link, useNavigate } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import type { IntegrityFlag } from "./api";
import { CasesManagePermission } from "./casesApi";

/** From a flag to the case handling it, or a new case about it, named after its rule. */
export function FlagCase({ flag }: { flag: IntegrityFlag }) {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const navigate = useNavigate();
  const open = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/integrity/cases", {
      body: { title: t(`portal.integrity.rule.${flag.rule}.title`, { defaultValue: flag.rule }), flagIds: [flag.id], assignee: null },
    })).data,
    onSuccess: async (file) => {
      if (file) {
        await navigate({ to: "/assets/integrity/cases/$caseId", params: { caseId: file.case.id } });
      }
    },
  });

  if (flag.caseId) {
    return (
      <Link to="/assets/integrity/cases/$caseId" params={{ caseId: flag.caseId }} className="text-primary underline underline-offset-4">
        {t("portal.integrity.case.openIt")}
      </Link>
    );
  }

  return flag.closedAt === null && can(CasesManagePermission)
    ? <Button variant="secondary" loading={open.isPending} onClick={() => { open.mutate(); }}>{t("portal.integrity.case.create")}</Button>
    : null;
}
