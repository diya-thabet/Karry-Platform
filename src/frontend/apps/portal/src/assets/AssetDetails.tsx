import { useState, type ReactNode } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useAccess } from "../app/api";
import { Facts } from "../shell/Facts";
import { AssetsManagePermission, useSiteNames, type Asset } from "./api";
import { AssetForm } from "./AssetForm";
import { AssetHeader } from "./AssetHeader";

/** A machine's own fields: read as a summary, and changed in the form that "Edit the details" opens (W-11). */
export function AssetDetails({ asset }: { asset: Asset }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [editing, setEditing] = useState(false);
  const editable = can(AssetsManagePermission) && asset.status !== "disposed";

  if (editing && editable) {
    return (
      <div className="flex flex-col gap-3">
        <AssetForm asset={asset} />
        <div><Button variant="ghost" onClick={() => { setEditing(false); }}>{t("portal.assets.closeEdit")}</Button></div>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-6">
      <AssetHeader asset={asset} />
      <AssetSummary asset={asset}>
        {editable && <div><Button onClick={() => { setEditing(true); }}>{t("portal.assets.edit")}</Button></div>}
      </AssetSummary>
    </div>
  );
}

function AssetSummary({ asset, children }: { asset: Asset; children: ReactNode }) {
  const { t, i18n } = useTranslation();
  const { name } = useSiteNames();
  const day = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(value));
  return (
    <Facts title={t("portal.assets.details")} facts={[
      { label: t("portal.assets.code"), value: asset.code, asWritten: true },
      { label: t("portal.assets.name"), value: asset.name, asWritten: true },
      { label: t("portal.assets.type"), value: t(`portal.assets.type.${asset.type}`) },
      { label: t("portal.assets.site"), value: name(asset.siteId), asWritten: true },
      { label: t("portal.assets.make"), value: asset.make, asWritten: true },
      { label: t("portal.assets.model"), value: asset.model, asWritten: true },
      { label: t("portal.assets.serialNumber"), value: asset.serialNumber, asWritten: true },
      { label: t("portal.assets.plate"), value: asset.plate, asWritten: true },
      { label: t("portal.assets.year"), value: asset.year == null ? null : String(asset.year) },
      { label: t("portal.assets.acquiredOn"), value: asset.acquiredOn ? day(asset.acquiredOn) : null },
    ]}>
      {children}
    </Facts>
  );
}
