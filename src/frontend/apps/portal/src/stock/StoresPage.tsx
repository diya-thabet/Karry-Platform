import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, DataTable, EmptyState, PageHeader } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { useSites } from "../sites/api";
import { InventoryFeature, StoresManagePermission, useStores, type Store } from "./api";
import { StoreStatus } from "./StoreStatus";

/** The company's stores (US-P5-INV-01): name, kind and the site each stands on. */
export function StoresPage() {
  return (
    <FeatureGate feature={InventoryFeature}>
      <Stores />
    </FeatureGate>
  );
}

function Stores() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [includeArchived, setIncludeArchived] = useState(false);
  const stores = useStores(includeArchived);
  const sites = useSites(true);
  const siteName = (id: string) => sites.data?.find((site) => site.id === id)?.name ?? "—";

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        title={t("portal.stores.title")}
        actions={can(StoresManagePermission) && (
          <Button asChild>
            <Link to="/stock/stores/new">{t("portal.stores.new")}</Link>
          </Button>
        )}
      />
      <Checkbox label={t("portal.stores.includeArchived")} checked={includeArchived} onChange={(e) => { setIncludeArchived(e.target.checked); }} className="self-start" />
      <DataTable<Store>
        caption={t("portal.stores.title")}
        rows={stores.data ?? []}
        rowKey={(store) => store.id}
        loading={stores.isPending && stores.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.stores.none")} />}
        columns={[
          {
            key: "name",
            header: t("portal.stores.name"),
            cell: (store) => (
              <Link to="/stock/stores/$storeId" params={{ storeId: store.id }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">
                {store.name}
              </Link>
            ),
          },
          { key: "kind", header: t("portal.stores.kind"), cell: (store) => t(`portal.stores.kind.${store.kind}`) },
          { key: "site", header: t("portal.stores.site"), cell: (store) => <span translate="no">{siteName(store.siteId)}</span> },
          { key: "status", header: t("portal.stores.status"), cell: (store) => <StoreStatus store={store} /> },
        ]}
      />
    </div>
  );
}
