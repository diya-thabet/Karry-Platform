import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { Coins, Fuel, Receipt } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { PageHeader, StatCard, TextField } from "@karry/ui";
import { defaultInputs, estimate, type RoiInputs } from "./roi";

type Field = keyof RoiInputs;

const fields: { key: Field; label: string; step?: string }[] = [
  { key: "machines", label: "machines" },
  { key: "fuelLitres", label: "fuelLitres" },
  { key: "fuelPrice", label: "fuelPrice", step: "0.01" },
  { key: "ticketsPerDay", label: "ticketsPerDay" },
  { key: "ticketValue", label: "ticketValue" },
  { key: "workingDays", label: "workingDays" },
  { key: "subscription", label: "subscription" },
  { key: "fuelSavingPct", label: "fuelSavingPct", step: "0.1" },
  { key: "ticketSavingPct", label: "ticketSavingPct", step: "0.1" },
];

/**
 * The savings calculator of the operator console (US-P3-GRW-02): sales types what a prospect says, with the conservative
 * assumptions in plain view and editable, and reads a monthly saving, the net of the subscription, and the payback.
 * Nothing is sent or stored.
 */
export function RoiPage() {
  const { t, i18n } = useTranslation();
  const [inputs, setInputs] = useState<RoiInputs>(defaultInputs);
  const result = estimate(inputs);
  const number = (value: number) => new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 }).format(value);

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        title={t("portal.operator.roi.title")}
        description={t("portal.operator.roi.description")}
        actions={<Link to="/operator" className="text-sm font-medium text-primary hover:underline">{t("portal.operator.backToCompanies")}</Link>}
      />
      <section aria-label={t("portal.operator.roi.inputs")} className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {fields.map((field) => (
          <TextField
            key={field.key}
            type="number"
            min="0"
            step={field.step ?? "1"}
            inputMode="decimal"
            label={t(`portal.operator.roi.${field.label}`)}
            description={field.key === "fuelLitres" ? t("portal.operator.roi.fuelLitresHint") : undefined}
            value={String(inputs[field.key])}
            onChange={(event) => { setInputs({ ...inputs, [field.key]: event.target.valueAsNumber }); }}
          />
        ))}
      </section>
      <section aria-label={t("portal.operator.roi.result")} className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <StatCard icon={Fuel} label={t("portal.operator.roi.fuelSaving")} value={number(result.fuelSaving)} hint={t("portal.operator.roi.litresHint", { litres: number(result.fuelLitres) })} />
        <StatCard icon={Receipt} label={t("portal.operator.roi.ticketSaving")} value={number(result.ticketSaving)} />
        <StatCard icon={Coins} label={t("portal.operator.roi.net")} value={number(result.net)} hint={t("portal.operator.roi.yearly", { amount: number(result.yearly) })} />
        <StatCard
          icon={Coins}
          label={t("portal.operator.roi.payback")}
          value={result.paybackMonths === null ? "—" : t("portal.operator.roi.months", { count: Number(result.paybackMonths.toFixed(1)) })}
        />
      </section>
      <p className="text-sm text-text-muted">{t("portal.operator.roi.note")}</p>
    </div>
  );
}
