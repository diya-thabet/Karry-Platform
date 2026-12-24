import { useTranslation } from "@karry/i18n";
import { StatusChip, type Status } from "@karry/ui";
import type { Transfer } from "./transferApi";
import { isLate } from "./transfers";

const looks: ReadonlyMap<string, Status> = new Map([["received", "ok"], ["disputed", "warning"]]);

/** Where a transfer stands; one still on the road after its day is late. */
export function TransferStatus({ transfer }: { transfer: Transfer }) {
  const { t } = useTranslation();
  if (isLate(transfer)) {
    return <StatusChip status="warning">{t("portal.transfers.late")}</StatusChip>;
  }

  return <StatusChip status={looks.get(transfer.status) ?? "pending"}>{t(`portal.transfers.status.${transfer.status}`)}</StatusChip>;
}
