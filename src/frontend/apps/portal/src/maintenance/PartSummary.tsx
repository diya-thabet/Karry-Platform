import { useTranslation } from "@karry/i18n";
import { Facts } from "../shell/Facts";
import { usePartText, type Part } from "./api";

/** A part as read by someone who cannot change it (and any archived part). */
export function PartSummary({ part }: { part: Part }) {
  const { t } = useTranslation();
  const text = usePartText();
  const { sheet } = part;
  const numbers = (sheet.partNumbers ?? []).map((n) => n.number).join(", ");

  return (
    <Facts title={t("portal.maintenance.details")} facts={[
      { label: t("portal.maintenance.name"), value: sheet.name, asWritten: true },
      { label: t("portal.maintenance.category"), value: t(`portal.maintenance.category.${sheet.category}`) },
      { label: t("portal.maintenance.criticality"), value: sheet.criticality },
      { label: t("portal.maintenance.machines"), value: text.machines(sheet.assetTypes) },
      { label: t("portal.maintenance.lives"), value: text.lives(sheet.lives) },
      { label: t("portal.maintenance.leadTime"), value: String(sheet.leadTimeDays ?? "") },
      { label: t("portal.maintenance.supplier"), value: sheet.supplier, asWritten: true },
      { label: t("portal.maintenance.partNumbers"), value: numbers, asWritten: true },
    ]} />
  );
}
