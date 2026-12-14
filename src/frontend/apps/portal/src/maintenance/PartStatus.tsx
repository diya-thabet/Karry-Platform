import { useTranslation } from "@karry/i18n";
import { StatusChip } from "@karry/ui";
import type { Part } from "./api";

/** Archived, or a library draft still to check, or in use. */
export function PartStatus({ part }: { part: Part }) {
  const { t } = useTranslation();
  if (part.status === "archived") {
    return <StatusChip status="pending">{t("portal.maintenance.status.archived")}</StatusChip>;
  }

  return part.sheet.unconfirmed
    ? <StatusChip status="pending">{t("portal.maintenance.status.draft")}</StatusChip>
    : <StatusChip status="ok">{t("portal.maintenance.status.active")}</StatusChip>;
}
