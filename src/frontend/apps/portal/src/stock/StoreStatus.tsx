import { useTranslation } from "@karry/i18n";
import { StatusChip } from "@karry/ui";
import type { Store } from "./api";

export function StoreStatus({ store }: { store: Store }) {
  const { t } = useTranslation();
  return store.status === "active"
    ? <StatusChip status="ok">{t("portal.stores.status.active")}</StatusChip>
    : <StatusChip status="pending">{t("portal.stores.status.archived")}</StatusChip>;
}
