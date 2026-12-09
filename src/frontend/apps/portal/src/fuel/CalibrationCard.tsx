import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState, type ChangeEvent } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, EmptyState, StatusChip, TextAreaField, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { calibrationsKey, CalibrationsManagePermission, useCalibrations, type CalibrationSummary, type Storage } from "./api";
import { useFuelFormat } from "./format";

/** The storage's calibration tables (dip to litres) and importing a new one from a spreadsheet's CSV. */
export function CalibrationCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const versions = useCalibrations(storage.id);
  const format = useFuelFormat();
  const imports = can(CalibrationsManagePermission) && storage.status === "active";

  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{t("portal.fuel.calibration")}</h2>
        <DataTable<CalibrationSummary>
          caption={t("portal.fuel.calibration")}
          rows={versions.data ?? []}
          rowKey={(v) => String(v.number)}
          loading={versions.isPending}
          empty={<EmptyState title={t("portal.fuel.noCalibration")} />}
          columns={[
            { key: "number", header: t("portal.fuel.version"), cell: (v) => format.number(v.number) },
            { key: "from", header: t("portal.fuel.from"), cell: (v) => format.day(v.effectiveFrom) },
            { key: "points", header: t("portal.fuel.points"), cell: (v) => format.number(v.points) },
            { key: "current", header: t("portal.fuel.status"), cell: (v) => v.inForce && <StatusChip status="ok">{t("portal.fuel.inForce")}</StatusChip> },
          ]}
        />
        {imports && <ImportForm storageId={storage.id} />}
      </div>
    </Card>
  );
}

function ImportForm({ storageId }: { storageId: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [csv, setCsv] = useState("");
  const [from, setFrom] = useState("");
  const add = useMutation({
    mutationFn: async () => withStepUp(async () => (await api.POST("/api/v1/fuel/storages/{storageId}/calibrations", {
      params: { path: { storageId } }, body: { csv, effectiveFrom: from || null },
    })).data),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: calibrationsKey(storageId) });
      toast({ status: "ok", title: t("portal.fuel.calibrationAdded") });
      setCsv("");
    },
  });
  const read = (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.currentTarget.files?.[0];
    if (file) void file.text().then(setCsv);
  };

  return (
    <form className="flex flex-col gap-4" noValidate aria-label={t("portal.fuel.newCalibration")} onSubmit={(event) => { event.preventDefault(); add.mutate(); }}>
      <h3 className="font-semibold">{t("portal.fuel.newCalibration")}</h3>
      <TextField type="file" accept=".csv,.txt,text/csv" label={t("portal.fuel.file")} onChange={read} />
      <TextAreaField label={t("portal.fuel.csv")} description={t("portal.fuel.csvHint")} rows={6} value={csv} onChange={(event) => { setCsv(event.currentTarget.value); }} />
      <TextField type="date" label={t("portal.fuel.from")} description={t("portal.fuel.fromHint")} value={from} onChange={(event) => { setFrom(event.currentTarget.value); }} />
      <div>
        <Button type="submit" loading={add.isPending} disabled={csv.trim() === ""}>{t("portal.fuel.import")}</Button>
      </div>
    </form>
  );
}
