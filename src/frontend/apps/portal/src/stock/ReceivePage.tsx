import { useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, TextAreaField, TextField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockReceivePermission, useBins, useItems, useStore, type Store } from "./api";
import { ReceiveLine } from "./ReceiveLine";
import { emptyDraft, emptyLine, MaxLines, toInput, type ReceiptDraft } from "./receiveDraft";
import { useReceive } from "./useReceive";

/** Goods that arrived in a store (US-P5-INV-04): the supplier and paper, then a line for each item, lot or serial number. */
export function ReceivePage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore(storeId);
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReceivePermission) || store.data.status === "archived"
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <ReceiveForm store={store.data} />}
    </FeatureGate>
  );
}

function ReceiveForm({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const navigate = useNavigate();
  const items = useItems(false).data ?? [];
  const bins = useBins(store.id).data ?? [];
  const receive = useReceive(store.id);
  const [draft, setDraft] = useState<ReceiptDraft>(emptyDraft);
  const change = (values: Partial<ReceiptDraft>) => { setDraft((current) => ({ ...current, ...values })); };
  const changeLine = (key: number, values: Partial<ReceiptDraft["lines"][number]>) => { change({ lines: draft.lines.map((row) => (row.key === key ? { ...row, ...values } : row)) }); };
  const send = () => {
    receive.mutate(toInput(draft, items), {
      onSuccess: () => {
        toast({ status: "ok", title: t("portal.receive.done") });
        void navigate({ to: "/stock/stores/$storeId/stock", params: { storeId: store.id } });
      },
    });
  };

  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.receive.title", { store: store.name })} titleTranslate="no" />
      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
        <Paper draft={draft} onChange={change} />
        <ul className="flex flex-col gap-4">
          {draft.lines.map((row, index) => (
            <ReceiveLine
              key={row.key}
              index={index + 1}
              row={row}
              item={items.find((item) => item.id === row.itemId)}
              choices={{ items, bins }}
              onChange={(values) => { changeLine(row.key, values); }}
              onRemove={draft.lines.length > 1 ? () => { change({ lines: draft.lines.filter((other) => other.key !== row.key) }); } : null}
            />
          ))}
        </ul>
        <div className="flex flex-wrap gap-3">
          <Button type="button" variant="secondary" disabled={draft.lines.length >= MaxLines} onClick={() => { change({ lines: [...draft.lines, emptyLine(draft.lines.reduce((high, row) => Math.max(high, row.key + 1), 0))] }); }}>
            {t("portal.receive.addLine")}
          </Button>
          <Button type="submit" disabled={receive.isPending}>{t("portal.receive.submit")}</Button>
        </div>
      </form>
    </div>
  );
}

/** Who sent the goods, on which paper, and when they arrived. */
function Paper({ draft, onChange }: { draft: ReceiptDraft; onChange: (values: Partial<ReceiptDraft>) => void }) {
  const { t } = useTranslation();
  return (
    <fieldset className="grid gap-4 md:grid-cols-3">
      <TextField label={t("portal.receive.supplier")} value={draft.supplier} required onChange={(e) => { onChange({ supplier: e.target.value }); }} />
      <TextField label={t("portal.receive.reference")} value={draft.reference} required onChange={(e) => { onChange({ reference: e.target.value }); }} />
      <TextField label={t("portal.receive.receivedOn")} type="date" value={draft.receivedOn} required onChange={(e) => { onChange({ receivedOn: e.target.value }); }} />
      <TextAreaField label={t("portal.receive.note")} value={draft.note} className="md:col-span-3" onChange={(e) => { onChange({ note: e.target.value }); }} />
    </fieldset>
  );
}
