import { useTranslation } from "@karry/i18n";
import { PageHeader } from "@karry/ui";
import { useAccess } from "../app/api";
import { Trail } from "../shell/Trail";
import { AssetsManagePermission, type Asset } from "./api";
import { AssetStatusChip } from "./AssetStatusChip";

/** The head of a machine's page: its code and name, its state, and why it cannot be changed when it cannot. */
export function AssetHeader({ asset }: { asset: Asset | null }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  return (
    <PageHeader
      breadcrumbs={<Trail steps={[{ to: "/assets", label: t("portal.nav.assets") }]} />}
      title={asset ? `${asset.code} · ${asset.name}` : t("portal.assets.new")}
      titleTranslate={asset ? "no" : undefined}
      status={asset && <AssetStatusChip status={asset.status} />}
    >
      {asset?.status === "disposed" && <p className="text-text-muted">{t("portal.assets.disposedHint")}</p>}
      {!can(AssetsManagePermission) && <p className="text-text-muted">{t("portal.assets.readOnly")}</p>}
    </PageHeader>
  );
}
