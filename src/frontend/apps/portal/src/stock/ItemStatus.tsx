import { useTranslation } from "@karry/i18n";
import { StatusChip } from "@karry/ui";
import type { Item } from "./api";

export function ItemStatus({ item }: { item: Item }) {
  const { t } = useTranslation();
  return item.archived
    ? <StatusChip status="pending">{t("portal.items.status.archived")}</StatusChip>
    : <StatusChip status="ok">{t("portal.items.status.active")}</StatusChip>;
}
