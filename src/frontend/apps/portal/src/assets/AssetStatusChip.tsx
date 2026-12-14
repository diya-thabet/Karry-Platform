import { useTranslation } from "@karry/i18n";
import { StatusChip, type Status } from "@karry/ui";

/** How each status looks: in use, waiting, or out of the fleet. */
const statusLook: Record<string, Status> = { active: "ok", "in-repair": "warning", idle: "pending", disposed: "error" };

export function AssetStatusChip({ status }: { status: string }) {
  const { t } = useTranslation();
  return <StatusChip status={statusLook[status] ?? "pending"}>{t(`portal.assets.status.${status}`)}</StatusChip>;
}
