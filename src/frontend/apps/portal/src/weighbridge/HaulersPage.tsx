import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, DataTable, EmptyState, PageHeader, StatusChip, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { Trail } from "../shell/Trail";
import { haulersKey, TrucksManagePermission, useHaulers, type Hauler, type HaulerInput } from "./api";
import { card, onText } from "./form";

/** The companies whose trucks cross the scale: a name unique however it is written, a phone; archived ones take no new truck. */
export function HaulersPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [includeArchived, setIncludeArchived] = useState(false);
  const haulers = useHaulers(includeArchived);
  const [editing, setEditing] = useState<Hauler | null>(null);

  return (
    <div className="flex max-w-4xl flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }, { to: "/settings/trucks", label: t("portal.trucks.title") }]} />}
        title={t("portal.haulers.title")}
      />
      {can(TrucksManagePermission) && <HaulerForm key={editing?.id ?? "new"} hauler={editing} onDone={() => { setEditing(null); }} />}
      <Checkbox label={t("portal.haulers.includeArchived")} checked={includeArchived} onChange={(e) => { setIncludeArchived(e.target.checked); }} className="self-start" />
      <DataTable<Hauler>
        caption={t("portal.haulers.title")}
        rows={haulers.data ?? []}
        rowKey={(hauler) => hauler.id}
        selectedKey={editing?.id}
        onSelect={can(TrucksManagePermission) ? (hauler) => { setEditing(hauler); } : undefined}
        loading={haulers.isPending && haulers.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.haulers.none")} />}
        columns={[
          { key: "name", header: t("portal.haulers.name"), cell: (hauler) => <span translate="no">{hauler.name}</span> },
          { key: "phone", header: t("portal.haulers.phone"), cell: (hauler) => <span translate="no" dir="ltr">{hauler.phone ?? "—"}</span> },
          {
            key: "status",
            header: t("portal.trucks.statusFilter"),
            cell: (hauler) => hauler.status === "active"
              ? <StatusChip status="ok">{t("portal.trucks.status.active")}</StatusChip>
              : <StatusChip status="pending">{t("portal.trucks.status.archived")}</StatusChip>,
          },
        ]}
      />
    </div>
  );
}

/** Saves the hauler (creates it when there is none yet) with the status given; then `onSaved`. */
function useSaveHauler(hauler: Hauler | null, onSaved: () => void) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  return useMutation({
    mutationFn: async (body: HaulerInput) => withStepUp(async () => hauler
      ? (await api.PUT("/api/v1/weighbridge/haulers/{haulerId}", { params: { path: { haulerId: hauler.id }, header: { "If-Match": hauler.version } }, body })).data
      : (await api.POST("/api/v1/weighbridge/haulers", { body })).data),
    onSuccess: async (saved) => {
      if (!saved) return;
      await queryClient.invalidateQueries({ queryKey: haulersKey });
      toast({ status: "ok", title: t("portal.haulers.saved") });
      onSaved();
    },
  });
}

/** The other status a hauler can take. */
const otherStatus = (hauler: Hauler): "active" | "archived" => (hauler.status === "active" ? "archived" : "active");

/** Archive or restore the chosen hauler, or leave it. */
function HaulerActions({ hauler, onToggle, onDone }: { hauler: Hauler; onToggle: () => void; onDone: () => void }) {
  const { t } = useTranslation();
  return (
    <>
      <Button type="button" variant="secondary" onClick={onToggle}>
        {hauler.status === "active" ? t("portal.trucks.archive") : t("portal.trucks.restore")}
      </Button>
      <Button type="button" variant="ghost" onClick={onDone}>{t("portal.haulers.cancel")}</Button>
    </>
  );
}

/** A new hauler, or the chosen one: its name and phone, archived or active. */
function HaulerForm({ hauler, onDone }: { hauler: Hauler | null; onDone: () => void }) {
  const { t } = useTranslation();
  const [name, setName] = useState(hauler?.name ?? "");
  const [phone, setPhone] = useState(hauler?.phone ?? "");
  const save = useSaveHauler(hauler, () => {
    setName("");
    setPhone("");
    onDone();
  });
  const saveAs = (status: "active" | "archived") => { save.mutate({ name, phone: phone.trim() || null, status }); };
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    saveAs(hauler?.status === "archived" ? "archived" : "active");
  };

  return (
    <form className={card} noValidate onSubmit={submit}>
      <h2 className="text-base font-semibold text-text">{hauler ? hauler.name : t("portal.haulers.new")}</h2>
      <div className="grid gap-4 md:grid-cols-2">
        <TextField label={t("portal.haulers.name")} description={t("portal.haulers.nameHint")} value={name} required onChange={onText(setName)} />
        <TextField label={t("portal.haulers.phone")} type="tel" dir="ltr" value={phone} onChange={onText(setPhone)} />
      </div>
      <div className="flex flex-wrap gap-2">
        <Button type="submit" loading={save.isPending}>{hauler ? t("portal.trucks.save") : t("portal.haulers.create")}</Button>
        {hauler && <HaulerActions hauler={hauler} onToggle={() => { saveAs(otherStatus(hauler)); }} onDone={onDone} />}
      </div>
    </form>
  );
}
