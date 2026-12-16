import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Dialog, SelectField, TextField } from "@karry/ui";
import { readingText } from "../assets/api";
import { removalReasons, useCountingMeters, useReadings } from "./installed";
import { ReadingFields } from "./ReadingFields";
import { useWorkAction, type WorkOrder } from "./workOrders";

/**
 * Verifies a replacement (US-P4-MNT-09 AC2): the meters read now, why the old part came off, its wear and the new part's serial
 * number. The server takes the old part off and puts the new one on, at the time the work was done, in the same save.
 */
export function ReplacementDialog({ order, close }: { order: WorkOrder; close: () => void }) {
  const { t } = useTranslation();
  const meters = useCountingMeters({ id: order.assetId });
  const readings = useReadings(meters);
  const [reason, setReason] = useState<string>(removalReasons[0]);
  const [wear, setWear] = useState("");
  const [serial, setSerial] = useState("");
  const act = useWorkAction(order, close);
  const wearMm = wear.trim() === "" ? null : readingText(wear);
  const wearWrong = wear.trim() !== "" && wearMm === null;
  const ready = readings.valid && !wearWrong;

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { close(); } }}
      title={t("portal.workOrders.do.verify")}
      description={t("portal.workOrders.replacementHint", { at: order.completedAt ? new Date(order.completedAt) : "" })}
      closeLabel={t("portal.workOrders.cancelDialog")}
      footer={(
        <>
          <Button variant="secondary" onClick={close}>{t("portal.workOrders.cancelDialog")}</Button>
          <Button loading={act.isPending} disabled={!ready} onClick={() => {
            act.mutate({
              action: "verify", reason: null, plan: null,
              replacement: { readings: readings.sent, reason, wearMm, serialNumber: serial.trim() === "" ? null : serial.trim() },
            });
          }}>{t("portal.workOrders.do.verify")}</Button>
        </>
      )}
    >
      <div className="grid gap-4">
        <SelectField label={t("portal.installed.reason")} value={reason} onValueChange={setReason}
          options={removalReasons.map((code) => ({ value: code, label: t(`portal.installed.reason.${code}`) }))} />
        <ReadingFields readings={readings} />
        <TextField label={t("portal.installed.wear")} inputMode="decimal" value={wear}
          error={wearWrong ? t("portal.assets.readingInvalid") : undefined} onChange={(event) => { setWear(event.currentTarget.value); }} />
        <TextField label={t("portal.workOrders.newSerial")} maxLength={60} value={serial} onChange={(event) => { setSerial(event.currentTarget.value); }} />
      </div>
    </Dialog>
  );
}
