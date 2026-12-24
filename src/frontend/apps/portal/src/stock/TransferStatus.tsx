import { useTranslation } from "@karry/i18n";
import { StatusChip } from "@karry/ui";
import type { Transfer } from "./transferApi";
import { isLate } from "./transfers";

/** Where a transfer stands; one still on the road after its day is late. */
export function TransferStatus({ transfer }: { transfer: Transfer }) {
  const { t } = useTranslation();
  return isLate(transfer)
    ? <StatusChip status="warning">{t("portal.transfers.late")}</StatusChip>
    : <StatusChip status={transfer.status === "received" ? "ok" : "pending"}>{t(`portal.transfers.status.${transfer.status}`)}</StatusChip>;
}
