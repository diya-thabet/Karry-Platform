import { useTranslation } from "@karry/i18n";
import { StatusChip, type DataTable } from "@karry/ui";
import type { ComponentProps } from "react";
import type { Meter } from "./api";
import { useFormat } from "./format";
import { OnShift } from "./OnShift";
import { useShiftReadings } from "./shiftReadings";

/** The meters table: what the office read, and the latest reading of the shifts for those who may see them. */
export function useMeterColumns(assetId: string): ComponentProps<typeof DataTable<Meter>>["columns"] {
  const { t } = useTranslation();
  const format = useFormat();
  const onShifts = useShiftReadings(assetId);
  return [
    { key: "kind", header: t("portal.assets.meterKind"), cell: (m) => t(`portal.assets.meterKind.${m.kind}`) },
    { key: "last", header: t("portal.assets.lastReading"), cell: (m) => `${format.number(m.lastValue)} ${t(`portal.assets.unit.${m.kind}`)}` },
    { key: "at", header: t("portal.assets.readAt"), cell: (m) => format.dateTime(m.lastReadAt) },
    ...(onShifts ? [{ key: "shift", header: t("portal.assets.shiftReading"), cell: (m: Meter) => <OnShift reading={onShifts.get(m.id)} kind={m.kind} /> }] : []),
    { key: "installed", header: t("portal.assets.installedOn"), cell: (m) => format.date(m.installedOn) },
    {
      key: "status",
      header: t("portal.assets.meterStatus"),
      cell: (m) => <StatusChip status={m.status === "ok" ? "ok" : "error"}>{t(`portal.assets.meterStatus.${m.status}`)}</StatusChip>,
    },
  ];
}
