import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, EmptyState, TextField, useToast } from "@karry/ui";
import { useApi, useCurrentTenant } from "../app/api";
import { typedNumber, useFuelFormat } from "./format";
import { pricesKey, useFuelPrices, type FuelPrice } from "./prices";

/** What the company paid for a litre, month by month: the monthly report values saved fuel at it (ADR-0053 §3). */
export function FuelPriceCard() {
  const { t, i18n } = useTranslation();
  const prices = useFuelPrices();
  const format = useFuelFormat();
  const money = (price: FuelPrice) =>
    new Intl.NumberFormat(intlLocale(i18n.language), { style: "currency", currency: price.currency, maximumFractionDigits: 4 }).format(Number(price.pricePerLitre));

  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{t("portal.fuel.prices.title")}</h2>
        <p className="text-sm text-text-muted">{t("portal.fuel.prices.description")}</p>
        <DataTable<FuelPrice>
          caption={t("portal.fuel.prices.title")}
          rows={prices.data ?? []}
          rowKey={(p) => `${p.month}-${p.setAt}`}
          loading={prices.isPending}
          empty={<EmptyState title={t("portal.fuel.prices.none")} />}
          columns={[
            { key: "month", header: t("portal.fuel.dashboard.month"), cell: (p) => t("portal.fuel.dashboard.monthName", { month: new Date(`${p.month}T00:00:00Z`) }) },
            { key: "price", header: t("portal.fuel.prices.price"), cell: money },
            { key: "set", header: t("portal.fuel.prices.setOn"), cell: (p) => format.time(p.setAt) },
          ]}
        />
        <PriceForm />
      </div>
    </Card>
  );
}

const empty = { month: "", price: "", currency: "" };

/** The price as it will be sent, or null while something is missing. */
function filled(draft: typeof empty, currency: string) {
  const price = typedNumber(draft.price);
  if (draft.month === "" || price === null) {
    return null;
  }

  return currency.length === 3 ? { month: `${draft.month}-01`, pricePerLitre: price, currency } : null;
}

/** A correction is another entry for the same month: the latest one counts. */
function PriceForm() {
  const { t } = useTranslation();
  const api = useApi();
  const { tenant } = useCurrentTenant();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [draft, setDraft] = useState(empty);
  const set = (change: Partial<typeof empty>) => { setDraft((current) => ({ ...current, ...change })); };
  const currency = (draft.currency || (tenant?.currency ?? "")).toUpperCase();
  const body = filled(draft, currency);
  const save = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/fuel/prices", { body: body ?? {} })).data,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: pricesKey });
      toast({ status: "ok", title: t("portal.fuel.prices.saved") });
      setDraft(empty);
    },
  });

  return (
    <form className="flex flex-col gap-4" noValidate aria-label={t("portal.fuel.prices.set")} onSubmit={(event) => { event.preventDefault(); save.mutate(); }}>
      <h3 className="font-semibold">{t("portal.fuel.prices.set")}</h3>
      <TextField type="month" label={t("portal.fuel.dashboard.month")} value={draft.month} onChange={(event) => { set({ month: event.currentTarget.value }); }} />
      <TextField label={t("portal.fuel.prices.price")} inputMode="decimal" value={draft.price} onChange={(event) => { set({ price: event.currentTarget.value }); }} />
      <TextField label={t("portal.fuel.prices.currency")} maxLength={3} value={currency} onChange={(event) => { set({ currency: event.currentTarget.value }); }} />
      <div>
        <Button type="submit" loading={save.isPending} disabled={body === null}>{t("portal.fuel.prices.set")}</Button>
      </div>
    </form>
  );
}
