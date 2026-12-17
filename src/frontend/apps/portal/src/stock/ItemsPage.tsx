import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, DataTable, EmptyState, PageHeader, TextField } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { maxLabels } from "../app/LabelPrintDialog";
import { ImportsPermission } from "../imports/api";
import { InventoryFeature, ItemsManagePermission, useItems, type Item } from "./api";
import { ItemStatus } from "./ItemStatus";
import { PrintLabelsButton } from "./PrintLabelsButton";

/** The company's items (US-P5-INV-02), found by code, name or part number. */
export function ItemsPage() {
  return (
    <FeatureGate feature={InventoryFeature}>
      <Items />
    </FeatureGate>
  );
}

function matches(item: Item, search: string) {
  const { code, name, partNumbers } = item.sheet;
  return [code, name, ...(partNumbers ?? []).map((one) => one.number)].some((text) => text.toLocaleLowerCase().includes(search));
}

function Items() {
  const { t } = useTranslation();
  const [includeArchived, setIncludeArchived] = useState(false);
  const [search, setSearch] = useState("");
  const items = useItems(includeArchived);
  const wanted = search.trim().toLocaleLowerCase();
  const shown = (items.data ?? []).filter((item) => matches(item, wanted));

  return (
    <div className="flex flex-col gap-4">
      <PageHeader title={t("portal.items.title")} actions={<ItemActions shown={shown} />} />
      <div className="flex flex-wrap items-end gap-4">
        <TextField label={t("portal.items.search")} type="search" value={search} onChange={(e) => { setSearch(e.target.value); }} />
        <Checkbox label={t("portal.items.includeArchived")} checked={includeArchived} onChange={(e) => { setIncludeArchived(e.target.checked); }} />
      </div>
      <DataTable<Item>
        caption={t("portal.items.title")}
        rows={shown}
        rowKey={(item) => item.id}
        loading={items.isPending && items.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.items.none")} />}
        columns={[
          {
            key: "code",
            header: t("portal.items.code"),
            cell: (item) => (
              <Link to="/stock/items/$itemId" params={{ itemId: item.id }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">
                {item.sheet.code}
              </Link>
            ),
          },
          { key: "name", header: t("portal.items.name"), cell: (item) => <span translate="no">{item.sheet.name}</span> },
          { key: "category", header: t("portal.items.category"), cell: (item) => t(`portal.items.category.${item.sheet.category}`) },
          { key: "unit", header: t("portal.items.unit"), cell: (item) => t(`portal.items.unit.${item.sheet.unit}`) },
          { key: "status", header: t("portal.items.status"), cell: (item) => <ItemStatus item={item} /> },
        ]}
      />
    </div>
  );
}

function ItemActions({ shown }: { shown: Item[] }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  if (!can(ItemsManagePermission)) {
    return null;
  }

  return (
    <div className="flex flex-wrap gap-3">
      <PrintLabelsButton items={shown.slice(0, maxLabels)} />
      {can(ImportsPermission) && (
        <Button asChild variant="secondary">
          <Link to="/settings/imports">{t("portal.items.import")}</Link>
        </Button>
      )}
      <Button asChild>
        <Link to="/stock/items/new">{t("portal.items.new")}</Link>
      </Button>
    </div>
  );
}
