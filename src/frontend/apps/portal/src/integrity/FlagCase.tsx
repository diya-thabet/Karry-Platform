import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useAccess } from "../app/api";
import type { IntegrityFlag } from "./api";
import { CasesManagePermission } from "./casesApi";
import { useOpenCase } from "./openCase";

/** From a flag to the case handling it, or a new case about it, named after its rule. */
export function FlagCase({ flag }: { flag: IntegrityFlag }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const open = useOpenCase();

  if (flag.caseId) {
    return (
      <Link to="/assets/integrity/cases/$caseId" params={{ caseId: flag.caseId }} className="text-primary underline underline-offset-4">
        {t("portal.integrity.case.openIt")}
      </Link>
    );
  }

  return flag.closedAt === null && can(CasesManagePermission)
    ? <Button variant="secondary" loading={open.isPending} onClick={() => { open.mutate([flag]); }}>{t("portal.integrity.case.create")}</Button>
    : null;
}
