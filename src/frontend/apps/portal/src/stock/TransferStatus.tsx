import { useTranslation } from "@karry/i18n";
import { StatusChip } from "@karry/ui";
import type { Transfer } from "./transferApi";
import { isLate } from "./transfers";

const looks = { prepared: "pending", dispatched: "pending", received: "ok", cancelled: "pending" } as const;

/** Where a transfer stands; one still on the road after its day is late. */
export function TransferStatus({ transfer }: { transfer: Transfer }) {
  const { t } = useTranslation();
  return isLate(transfer)
    ? <StatusChip status="warning">{t("portal.transfers.late")}</StatusChip>
    : <StatusChip status={looks[transfer.status]}>{t(`portal.transfers.status.${transfer.status}`)}</StatusChip>;
}
