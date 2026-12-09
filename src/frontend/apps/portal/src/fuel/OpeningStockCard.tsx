import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, EmptyState, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { openingKey, StockOpenPermission, useOpeningStocks, type OpeningStock, type Storage } from "./api";
import { typedNumber, useFuelFormat } from "./format";

/** The stock the storage started from (US-P3-FUEL-01 AC2): the last declaration counts, earlier ones are kept. */
export function OpeningStockCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const openings = useOpeningStocks(storage.id);
  const format = useFuelFormat();
  const declares = can(StockOpenPermission) && storage.status === "active";

  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{t("portal.fuel.opening")}</h2>
        <DataTable<OpeningStock>
          caption={t("portal.fuel.opening")}
          rows={openings.data ?? []}
          rowKey={(o) => String(o.number)}
          loading={openings.isPending}
          empty={<EmptyState title={t("portal.fuel.noOpening")} />}
          columns={[
            { key: "on", header: t("portal.fuel.measuredOn"), cell: (o) => format.day(o.on) },
            { key: "dip", header: t("portal.fuel.dip"), cell: (o) => format.number(o.dipCm) },
            { key: "litres", header: t("portal.fuel.litres"), cell: (o) => format.number(o.litres) },
            { key: "reason", header: t("portal.fuel.reason"), cell: (o) => o.reason ?? "—" },
          ]}
        />
        {declares && openings.data && <DeclareForm storageId={storage.id} correction={openings.data.length > 0} />}
      </div>
    </Card>
  );
}

const empty = { dip: "", on: "", reason: "" };

/** A dip is needed, and a correction says why. */
function ready(draft: typeof empty, correction: boolean): boolean {
  const explained = !correction || draft.reason.trim().length >= 10;
  return typedNumber(draft.dip) !== null && explained;
}

/** Declaring asks for a recent sign-in. */
function DeclareForm({ storageId, correction }: { storageId: string; correction: boolean }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [draft, setDraft] = useState(empty);
  const set = (change: Partial<typeof empty>) => { setDraft((current) => ({ ...current, ...change })); };
  const declare = useMutation({
    mutationFn: async () => withStepUp(async () => (await api.POST("/api/v1/fuel/storages/{storageId}/opening-stock", {
      params: { path: { storageId } },
      body: { dipCm: typedNumber(draft.dip), on: draft.on || null, reason: draft.reason.trim() || null },
    })).data),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: openingKey(storageId) });
      toast({ status: "ok", title: t("portal.fuel.declared") });
      setDraft(empty);
    },
  });
  const label = t(correction ? "portal.fuel.correct" : "portal.fuel.declare");

  return (
    <form className="flex flex-col gap-4" noValidate aria-label={label} onSubmit={(event) => { event.preventDefault(); declare.mutate(); }}>
      <h3 className="font-semibold">{label}</h3>
      <TextField label={t("portal.fuel.dip")} description={t("portal.fuel.dipHint")} inputMode="decimal" value={draft.dip} onChange={(event) => { set({ dip: event.currentTarget.value }); }} />
      <TextField type="date" label={t("portal.fuel.measuredOn")} value={draft.on} onChange={(event) => { set({ on: event.currentTarget.value }); }} />
      {correction && <TextField label={t("portal.fuel.reason")} maxLength={500} value={draft.reason} onChange={(event) => { set({ reason: event.currentTarget.value }); }} />}
      <div>
        <Button type="submit" loading={declare.isPending} disabled={!ready(draft, correction)}>{label}</Button>
      </div>
    </form>
  );
}
