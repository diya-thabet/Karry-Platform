import { useTranslation } from "@karry/i18n";
import { StatusChip, type Status } from "@karry/ui";
import type { DueItem } from "./plans";

const tones: Record<string, Status> = { overdue: "error", due_soon: "warning", ok: "ok", not_applicable: "pending" };

/** Where a task stands on a machine, in words and with its icon. */
export function DueChip({ item }: { item: DueItem }) {
  const { t } = useTranslation();
  return <StatusChip status={tones[item.state] ?? "pending"}>{t(`portal.plans.state.${item.state}`)}</StatusChip>;
}
