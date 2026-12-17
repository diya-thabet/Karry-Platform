import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useCurrentTenant, useWithStepUp } from "../app/api";
import { todayIn } from "../sites/api";
import { keepersKey, StoresManagePermission, type Keeper, type Store } from "./api";

/** Who is responsible for the store, and from when to when (US-P5-INV-01 AC2). A duty is ended, never removed. */
export function KeepersPanel({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const { tenant } = useCurrentTenant();
  const today = todayIn(tenant?.timeZone ?? "UTC");
  const manages = can(StoresManagePermission) && store.status === "active";

  return (
    <section className="flex flex-col gap-4">
      <h2 className="text-lg font-semibold">{t("portal.stores.keepers.title")}</h2>
      <Duties store={store} today={today} manages={manages} />
      {manages && <AssignKeeper store={store} today={today} />}
    </section>
  );
}

function Duties({ store, today, manages }: { store: Store; today: string; manages: boolean }) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const path = { warehouseId: store.id };
  const keepers = useQuery({
    queryKey: keepersKey(store.id),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/keepers", { params: { path } })).data?.items ?? [],
  });
  const day = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(`${value}T00:00:00Z`));
  // Only a duty that has begun and has no last day yet can be ended today.
  const open = (keeper: Keeper) => !keeper.to && keeper.from <= today;

  return (
    <DataTable<Keeper>
      caption={t("portal.stores.keepers.title")}
      rows={keepers.data ?? []}
      rowKey={(keeper) => keeper.id}
      loading={keepers.isPending}
      empty={<EmptyState title={t("portal.stores.keepers.none")} />}
      columns={[
        { key: "name", header: t("portal.stores.keepers.person"), cell: (keeper) => <span translate="no">{keeper.name || "—"}</span> },
        { key: "from", header: t("portal.stores.keepers.from"), cell: (keeper) => day(keeper.from) },
        { key: "to", header: t("portal.stores.keepers.to"), cell: (keeper) => (keeper.to ? day(keeper.to) : "—") },
        { key: "end", header: t("portal.stores.keepers.duty"), cell: (keeper) => manages && open(keeper) && <EndDuty store={store} keeper={keeper} today={today} /> },
      ]}
    />
  );
}

function EndDuty({ store, keeper, today }: { store: Store; keeper: Keeper; today: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const end = useMutation({
    mutationFn: async () => withStepUp(async () => (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/keepers/{dutyId}/end", {
      params: { path: { warehouseId: store.id, dutyId: keeper.id } }, body: { lastDay: today },
    })).data),
    onSuccess: async (saved) => {
      if (saved) {
        await queryClient.invalidateQueries({ queryKey: keepersKey(store.id) });
        toast({ status: "ok", title: t("portal.stores.keepers.ended") });
      }
    },
  });

  return (
    <Button variant="secondary" loading={end.isPending} onClick={() => { end.mutate(); }}>
      {t("portal.stores.keepers.end", { name: keeper.name })}
    </Button>
  );
}

function AssignKeeper({ store, today }: { store: Store; today: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const path = { warehouseId: store.id };
  const [userId, setUserId] = useState("");
  const [from, setFrom] = useState(today);
  const [to, setTo] = useState("");
  const people = useQuery({
    queryKey: [...keepersKey(store.id), "candidates"],
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/keeper-candidates", { params: { path } })).data?.items ?? [],
  });
  const assign = useMutation({
    mutationFn: async () => withStepUp(async () => (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/keepers", {
      params: { path }, body: { userId, from, to: to || null },
    })).data),
    onSuccess: async (saved) => {
      if (saved) {
        await queryClient.invalidateQueries({ queryKey: keepersKey(store.id) });
        setUserId("");
        setTo("");
        toast({ status: "ok", title: t("portal.stores.keepers.assigned") });
      }
    },
  });

  return (
    <form
      aria-label={t("portal.stores.keepers.add")}
      className="grid items-end gap-4 md:grid-cols-4"
      noValidate
      onSubmit={(event) => { event.preventDefault(); assign.mutate(); }}
    >
      <SelectField
        label={t("portal.stores.keepers.person")}
        value={userId}
        onValueChange={setUserId}
        options={(people.data ?? []).map((person) => ({ value: person.userId, label: person.name }))}
      />
      <TextField label={t("portal.stores.keepers.from")} type="date" value={from} onChange={(e) => { setFrom(e.target.value); }} />
      <TextField label={t("portal.stores.keepers.to")} type="date" value={to} onChange={(e) => { setTo(e.target.value); }} />
      <div>
        <Button type="submit" loading={assign.isPending} disabled={!userId || !from}>{t("portal.stores.keepers.add")}</Button>
      </div>
    </form>
  );
}
