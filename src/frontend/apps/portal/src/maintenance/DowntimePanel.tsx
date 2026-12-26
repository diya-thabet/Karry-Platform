import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, SelectField, TextField } from "@karry/ui";
import { useAccess, useEntitlements } from "../app/api";
import { localInstant, type Asset } from "../assets/api";
import { MaintenanceFeature } from "./api";
import { downtimeCauses, useCorrectCause, useDowntime, useRecordDowntime, type Downtime } from "./downtime";
import { InstallationsManagePermission, InstallationsReadPermission } from "./installed";
import { StopEnd } from "./StopEnd";

/** When a machine was down, why and how it was known (US-P4-MNT-11), for those who may see its parts. */
export function DowntimePanel({ asset }: { asset: Asset }) {
  const { can } = useAccess();
  const { includes } = useEntitlements();
  return can(InstallationsReadPermission) && includes(MaintenanceFeature) ? <MachineDowntime asset={asset} /> : null;
}

function useCauseOptions() {
  const { t } = useTranslation();
  return downtimeCauses.map((code) => ({ value: code, label: t(`portal.downtime.cause.${code}`) }));
}

/** A person's own record of a stop no source knows. */
function RecordForm({ asset, close }: { asset: Asset; close: () => void }) {
  const { t } = useTranslation();
  const causes = useCauseOptions();
  const [cause, setCause] = useState<string>(downtimeCauses[0]);
  const [start, setStart] = useState("");
  const [end, setEnd] = useState("");
  const [note, setNote] = useState("");
  const save = useRecordDowntime(asset.id, close);
  const startedAt = localInstant(start);
  const endedAt = end === "" ? null : localInstant(end);
  const ready = startedAt !== null && (end === "" || (endedAt !== null && endedAt > startedAt));
  return (
    <form noValidate aria-label={t("portal.downtime.record")} className="grid items-end gap-4 md:grid-cols-2" onSubmit={(event) => {
      event.preventDefault();
      if (ready) {
        save.mutate({ assetId: asset.id, startedAt, endedAt, cause, note });
      }
    }}>
      <SelectField label={t("portal.downtime.why")} value={cause} onValueChange={setCause} options={causes} />
      <TextField type="datetime-local" label={t("portal.downtime.from")} value={start} onChange={(event) => { setStart(event.currentTarget.value); }} />
      <TextField type="datetime-local" label={t("portal.downtime.to")} description={t("portal.downtime.stillDown")} value={end} onChange={(event) => { setEnd(event.currentTarget.value); }} />
      <TextField label={t("portal.downtime.note")} maxLength={200} value={note} onChange={(event) => { setNote(event.currentTarget.value); }} />
      <div className="flex gap-2 md:col-span-2">
        <Button type="submit" loading={save.isPending} disabled={!ready}>{t("portal.downtime.save")}</Button>
        <Button variant="ghost" onClick={close}>{t("portal.installed.cancel")}</Button>
      </div>
    </form>
  );
}

/** The cause as words, or a choice to correct it: a shift stop is computed, so it is corrected on its entry. */
function Cause({ row, assetId, manage }: { row: Downtime; assetId: string; manage: boolean }) {
  const { t } = useTranslation();
  const causes = useCauseOptions();
  const correct = useCorrectCause(assetId);
  if (!manage || row.placed) {
    return <span>{t(`portal.downtime.cause.${row.cause}`)}</span>;
  }

  return <SelectField label={t("portal.downtime.why")} value={row.cause} onValueChange={(cause) => { correct.mutate({ id: row.id, cause }); }} options={causes} />;
}

function MachineDowntime({ asset }: { asset: Asset }) {
  const { t, i18n } = useTranslation();
  const { can } = useAccess();
  const events = useDowntime(asset.id);
  const [recording, setRecording] = useState(false);
  const manage = can(InstallationsManagePermission);
  const moment = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" });
  const columns = [
    { key: "from", header: t("portal.downtime.from"), cell: (row: Downtime) => `${row.placed ? "≈ " : ""}${moment.format(new Date(row.startedAt))}` },
    { key: "to", header: t("portal.downtime.to"), cell: (row: Downtime) => <StopEnd row={row} manage={manage} moment={moment} /> },
    { key: "why", header: t("portal.downtime.why"), cell: (row: Downtime) => <Cause row={row} assetId={asset.id} manage={manage} /> },
    { key: "source", header: t("portal.downtime.source"), cell: (row: Downtime) => t(`portal.downtime.source.${row.source}`) },
  ];
  return (
    <section aria-labelledby="asset-downtime" className="flex max-w-4xl flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-shadow)]">
      <h2 id="asset-downtime" className="text-base font-semibold">{t("portal.downtime.title")}</h2>
      {manage && !recording && <div><Button onClick={() => { setRecording(true); }}>{t("portal.downtime.record")}</Button></div>}
      {recording && <RecordForm asset={asset} close={() => { setRecording(false); }} />}
      <DataTable<Downtime> caption={t("portal.downtime.title")} rows={events.data ?? []} rowKey={(row) => row.id} loading={events.isPending}
        empty={<EmptyState title={t("portal.downtime.none")} />} columns={columns} />
    </section>
  );
}
