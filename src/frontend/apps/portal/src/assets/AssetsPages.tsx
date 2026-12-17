import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState, type SyntheticEvent } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, EmptyState, PageHeader, PageSkeleton, SelectField, TextField } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { ConsumptionPanel } from "../fuel/ConsumptionPanel";
import { StoragesReadPermission } from "../fuel/api";
import { HoldsReadPermission } from "../holds/HoldsPage";
import { FlagsReadPermission } from "../integrity/api";
import { EntryHistory } from "../verification/EntryHistory";
import { EntriesReadPermission } from "../verification/queue";
import { LabelPanel, MetersPanel, PhotoPanel, PlacePanel } from "./AssetPanels";
import { AssetDetails } from "./AssetDetails";
import { AssetForm } from "./AssetForm";
import { AssetStatusChip } from "./AssetStatusChip";
import { maxLabels } from "../app/LabelPrintDialog";
import { AssetLabelDialog } from "./AssetLabelDialog";
import { FuelTankPanel } from "./FuelTankPanel";
import { DowntimePanel } from "../maintenance/DowntimePanel";
import { FittedPartsPanel } from "../maintenance/FittedPartsPanel";
import { assetKey, assetsKey, AssetsManagePermission, assetStatuses, useAssetTypes, useSiteNames, type Asset } from "./api";

/** "Any" in a filter: the select needs a value of its own. */
const any = "any";
const pageSize = 50;

interface Filters {
  q: string;
  siteId: string;
  type: string;
  status: string;
}

/** The machine register (US-P1-AST-02 AC4): search by code, name, make, model, serial or plate, filters, labels. */
export function AssetsPage() {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const types = useAssetTypes();
  const { sites, name } = useSiteNames();
  const [typed, setTyped] = useState("");
  const [filters, setFilters] = useState<Filters>({ q: "", siteId: any, type: any, status: any });
  const [printing, setPrinting] = useState(false);
  const set = (key: keyof Filters, value: string) => { setFilters((current) => ({ ...current, [key]: value })); };

  const assets = useInfiniteQuery({
    queryKey: [...assetsKey, filters],
    queryFn: async ({ pageParam }) => (await api.GET("/api/v1/assets", {
      params: {
        query: {
          limit: pageSize,
          ...(filters.q ? { q: filters.q } : {}),
          ...(filters.siteId === any ? {} : { siteId: filters.siteId }),
          ...(filters.type === any ? {} : { type: filters.type }),
          ...(filters.status === any ? {} : { status: filters.status }),
          ...(pageParam ? { cursor: pageParam } : {}),
        },
      },
    })).data ?? { items: [], nextCursor: null },
    initialPageParam: "",
    getNextPageParam: (page) => page.nextCursor ?? undefined,
  });
  const rows = assets.data?.pages.flatMap((page) => page.items) ?? [];

  const search = (event: SyntheticEvent) => {
    event.preventDefault();
    set("q", typed.trim());
  };

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        title={t("portal.nav.assets")}
        actions={(can(AssetsManagePermission) || can(HoldsReadPermission) || can(FlagsReadPermission)) && (
          <>
            {can(HoldsReadPermission) && (
              <Button variant="secondary" asChild>
                <Link to="/assets/holds">{t("portal.holds.title")}</Link>
              </Button>
            )}
            {can(FlagsReadPermission) && (
              <Button variant="secondary" asChild>
                <Link to="/assets/integrity">{t("portal.integrity.flags.title")}</Link>
              </Button>
            )}
            {can(AssetsManagePermission) && (
              <>
                <Button variant="secondary" disabled={rows.length === 0} onClick={() => { setPrinting(true); }}>{t("portal.assets.printLabels")}</Button>
                <Button asChild>
                  <Link to="/assets/new">{t("portal.assets.new")}</Link>
                </Button>
              </>
            )}
          </>
        )}
      />

      <form role="search" className="flex flex-wrap items-end gap-2" onSubmit={search}>
        <TextField className="min-w-64" label={t("portal.assets.search")} description={t("portal.assets.searchHint")} type="search" value={typed} onChange={(e) => { setTyped(e.target.value); }} />
        <Button type="submit" variant="secondary">{t("portal.assets.searchButton")}</Button>
      </form>
      <div className="grid gap-4 md:grid-cols-3">
        <SelectField
          label={t("portal.assets.site")}
          value={filters.siteId}
          onValueChange={(value) => { set("siteId", value); }}
          options={[{ value: any, label: t("portal.assets.anySite") }, ...sites.map((site) => ({ value: site.id, label: site.name }))]}
        />
        <SelectField
          label={t("portal.assets.type")}
          value={filters.type}
          onValueChange={(value) => { set("type", value); }}
          options={[{ value: any, label: t("portal.assets.anyType") }, ...(types.data ?? []).map((type) => ({ value: type.code, label: t(`portal.assets.type.${type.code}`) }))]}
        />
        <SelectField
          label={t("portal.assets.status")}
          value={filters.status}
          onValueChange={(value) => { set("status", value); }}
          options={[{ value: any, label: t("portal.assets.inFleet") }, ...assetStatuses.map((status) => ({ value: status, label: t(`portal.assets.status.${status}`) }))]}
        />
      </div>

      <DataTable<Asset>
        caption={t("portal.nav.assets")}
        rows={rows}
        rowKey={(asset) => asset.id}
        loading={assets.isPending}
        empty={<EmptyState title={t("portal.assets.none")} />}
        columns={[
          { key: "code", header: t("portal.assets.code"), cell: (asset) => <span translate="no">{asset.code}</span> },
          {
            key: "name",
            header: t("portal.assets.name"),
            cell: (asset) => (
              <Link to="/assets/$assetId" params={{ assetId: asset.id }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">
                {asset.name}
              </Link>
            ),
          },
          { key: "type", header: t("portal.assets.type"), cell: (asset) => t(`portal.assets.type.${asset.type}`) },
          { key: "plate", header: t("portal.assets.plateOrSerial"), cell: (asset) => <span translate="no">{asset.plate ?? asset.serialNumber ?? "—"}</span> },
          { key: "site", header: t("portal.assets.site"), cell: (asset) => <span translate="no">{name(asset.siteId)}</span> },
          { key: "status", header: t("portal.assets.status"), cell: (asset) => <AssetStatusChip status={asset.status} /> },
        ]}
      />
      {assets.hasNextPage && (
        <div>
          <Button variant="secondary" loading={assets.isFetchingNextPage} onClick={() => void assets.fetchNextPage()}>{t("portal.assets.more")}</Button>
        </div>
      )}
      <AssetLabelDialog open={printing} onOpenChange={setPrinting} assets={rows.slice(0, maxLabels)} />
    </div>
  );
}

/** One machine: details, where it is, photo, label and meters; or a new machine. */
export function AssetPage({ assetId }: { assetId?: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const asset = useQuery({
    queryKey: assetKey(assetId ?? "new"),
    queryFn: async () => (await api.GET("/api/v1/assets/{assetId}", { params: { path: { assetId: assetId ?? "" } } })).data ?? null,
    enabled: assetId !== undefined,
  });

  if (assetId === undefined) {
    return <AssetForm asset={null} />;
  }

  if (asset.isPending) {
    return <PageSkeleton />;
  }

  if (!asset.data) {
    return <EmptyState icon={SearchX} title={t("portal.notFound")} />;
  }

  return (
    <div className="flex flex-col gap-8">
      <div className="flex max-w-4xl flex-col gap-8">
        <AssetDetails key={asset.data.id} asset={asset.data} />
        <PlacePanel asset={asset.data} />
        <FuelTankPanel asset={asset.data} />
        {can(StoragesReadPermission) && <ConsumptionPanel assetId={asset.data.id} />}
        <div className="grid gap-8 lg:grid-cols-2">
          <PhotoPanel asset={asset.data} />
          <LabelPanel asset={asset.data} />
        </div>
        <MetersPanel asset={asset.data} />
        <FittedPartsPanel asset={asset.data} />
        <DowntimePanel asset={asset.data} />
      </div>
      {/* Its shifts with their meter photos, today's and older ones, over a period (owner's review 2026-11-27). */}
      {can(EntriesReadPermission) && (
        <Card title={t("portal.history.machine")} description={t("portal.history.description")}>
          <EntryHistory assetId={asset.data.id} />
        </Card>
      )}
    </div>
  );
}
