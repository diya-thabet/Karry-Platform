import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, SelectField, TextField } from "@karry/ui";
import { useCurrentTenant } from "../app/api";
import { localInstant, type Asset } from "../assets/api";
import { useParts, type Part } from "./api";
import { moneyText, useCountingMeters, useFit, useReadings, type FitInput } from "./installed";
import { ReadingFields } from "./ReadingFields";

const empty = { componentTypeId: "", position: "", serialNumber: "", installedAt: "", cost: "", estimated: false };

type Draft = typeof empty;

/** What is sent for a draft, its time and cost already read. */
function bodyOf(draft: Draft, read: { installedAt: string | null; cost: string | null; currency: string }): FitInput {
  return {
    componentTypeId: draft.componentTypeId,
    position: draft.position.trim(),
    serialNumber: draft.serialNumber.trim() || null,
    installedAt: read.installedAt,
    costAmount: read.cost,
    costCurrency: read.cost === null ? null : read.currency,
    estimated: draft.estimated,
  };
}

/** The fitting as typed: what is sent, and which fields are wrong. */
function useFitDraft(currency: string) {
  const [draft, setDraft] = useState<Draft>(empty);
  const installedAt = draft.installedAt === "" ? null : localInstant(draft.installedAt);
  const cost = draft.cost.trim() === "" ? null : moneyText(draft.cost);
  const wrong = { installedAt: draft.installedAt !== "" && installedAt === null, cost: draft.cost.trim() !== "" && cost === null };
  const body = bodyOf(draft, { installedAt, cost, currency });
  const ready = draft.componentTypeId !== "" && draft.position.trim() !== "" && !wrong.installedAt && !wrong.cost;
  return { draft, set: <K extends keyof Draft>(key: K, value: Draft[K]) => { setDraft((current) => ({ ...current, [key]: value })); }, wrong, ready, body };
}

type FitDraft = ReturnType<typeof useFitDraft>;

/** Puts a part of the catalogue on a position of the machine, with the meters at that moment (US-P4-MNT-02). */
export function FitPartForm({ asset, priceable, close }: { asset: Asset; priceable: boolean; close: () => void }) {
  const { t } = useTranslation();
  const { tenant } = useCurrentTenant();
  const parts = useParts();
  const meters = useCountingMeters(asset);
  const readings = useReadings(meters);
  const currency = tenant?.currency ?? "EUR";
  const fit = useFitDraft(currency);
  const save = useFit(asset, close);
  const fitting = (parts.data ?? []).filter((part) => part.sheet.assetTypes.includes(asset.type));

  if (parts.data && fitting.length === 0) {
    return <p role="status" className="text-text-muted">{t("portal.installed.noParts")}</p>;
  }

  return (
    <form noValidate aria-label={t("portal.installed.fit")} className="grid items-end gap-4 md:grid-cols-2" onSubmit={(event) => {
      event.preventDefault();
      if (fit.ready && readings.valid) {
        save.mutate({ ...fit.body, readings: readings.sent });
      }
    }}>
      <PartChoice parts={fitting} fit={fit} />
      <FitFields fit={fit} />
      <ReadingFields readings={readings} />
      {priceable && (
        <TextField label={t("portal.installed.costIn", { currency })} inputMode="decimal" value={fit.draft.cost}
          error={fit.wrong.cost ? t("portal.installed.costInvalid") : undefined} onChange={(event) => { fit.set("cost", event.currentTarget.value); }} />
      )}
      <Checkbox label={t("portal.installed.estimatedHelp")} checked={fit.draft.estimated} onChange={(event) => { fit.set("estimated", event.currentTarget.checked); }} />
      <div className="flex gap-2 md:col-span-2">
        <Button type="submit" loading={save.isPending} disabled={!fit.ready || !readings.valid}>{t("portal.installed.saveFit")}</Button>
        <Button variant="ghost" onClick={close}>{t("portal.installed.cancel")}</Button>
      </div>
    </form>
  );
}

function PartChoice({ parts, fit }: { parts: readonly Part[]; fit: FitDraft }) {
  const { t } = useTranslation();
  return (
    <SelectField label={t("portal.installed.part")} value={fit.draft.componentTypeId} onValueChange={(value) => { fit.set("componentTypeId", value); }}
      options={parts.map((part) => ({ value: part.id, label: part.sheet.name }))} />
  );
}

function FitFields({ fit }: { fit: FitDraft }) {
  const { t } = useTranslation();
  return (
    <>
      <TextField label={t("portal.installed.position")} description={t("portal.installed.positionHelp")} maxLength={60} value={fit.draft.position}
        onChange={(event) => { fit.set("position", event.currentTarget.value); }} />
      <TextField label={t("portal.installed.serial")} maxLength={60} value={fit.draft.serialNumber} onChange={(event) => { fit.set("serialNumber", event.currentTarget.value); }} />
      <TextField type="datetime-local" label={t("portal.installed.fittedOn")} description={t("portal.installed.nowIfEmpty")} value={fit.draft.installedAt}
        error={fit.wrong.installedAt ? t("portal.installed.timeInvalid") : undefined} onChange={(event) => { fit.set("installedAt", event.currentTarget.value); }} />
    </>
  );
}
