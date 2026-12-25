import { useEffect, useState } from "react";
import { CircleAlert, TriangleAlert } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { CustomerRow, DeskTicketRecord, OpenTruckRecord, TruckRow } from "@karry/offline";
import { StatusChip, TextField } from "@karry/ui";
import { orderAtDesk, withOrder, type OrderAtDesk } from "./deskOrders";
import { IndicatorPhoto, type PassOneEnvironment } from "./PassOne";
import { PricePreview } from "./PricePreview";
import { overrideReasonMaxLength, passTwoResult, type PassTwoInput, type PassTwoResult } from "./passTwoRules";
import { TicketSigning } from "./TicketSigning";

/** The net and what the server will say: a refusal, the warnings, the flags the ticket carries for review. */
function Outcome({ result }: { result: PassTwoResult }) {
  const { t, i18n } = useTranslation();
  const { check, warnings } = result;
  const kg = (value: number) => new Intl.NumberFormat(intlLocale(i18n.language)).format(value);
  return (
    <div className="flex flex-col gap-3">
      {check.net !== null && <p className="text-3xl font-bold" role="status">{t("field.desk.net", { value: kg(check.net) })}</p>}
      {check.error && (
        <p role="alert" className="flex items-start gap-2 rounded-xl border-[length:var(--karry-border-width)] border-danger p-4 font-medium text-danger">
          <CircleAlert aria-hidden className="size-6 shrink-0" />
          {t(`field.desk.refused.${check.error.replace("weighbridge.", "")}`)}
        </p>
      )}
      {warnings.map((warning) => (
        <p key={warning} className="flex items-start gap-2 rounded-xl bg-warning-soft p-4 font-medium">
          <TriangleAlert aria-hidden className="size-6 shrink-0 text-warning" />
          {t(`field.desk.warning.${warning}`)}
        </p>
      ))}
      {check.flags.length > 0 && (
        <p className="flex flex-wrap items-center gap-2">
          {t("field.desk.flagged")}
          {check.flags.map((flag) => <StatusChip key={flag} status="warning">{t(`field.desk.flag.${flag}`)}</StatusChip>)}
        </p>
      )}
    </div>
  );
}

/** A blocked customer's override (RULE-WB-07): the site manager who allows it, and why. */
function OverrideFields({ input, change }: { input: PassTwoInput; change: (values: Partial<PassTwoInput>) => void }) {
  const { t } = useTranslation();
  return (
    <fieldset className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-border p-4">
      <legend className="px-1 font-semibold">{t("field.desk.override")}</legend>
      <TextField label={t("field.desk.overrideBy")} autoComplete="off" value={input.overrideBy} onChange={(e) => { change({ overrideBy: e.target.value }); }} />
      <TextField label={t("field.desk.overrideReason")} autoComplete="off" maxLength={overrideReasonMaxLength} value={input.overrideReason}
        onChange={(e) => { change({ overrideReason: e.target.value }); }} />
    </fieldset>
  );
}

/** The open truck's order and its progress at the desk, once read; null for none. */
function useOrderAtDesk(environment: PassOneEnvironment, orderId: string | undefined) {
  const [progress, setProgress] = useState<OrderAtDesk | null>(null);
  useEffect(() => {
    if (orderId) {
      void orderAtDesk(environment.db, orderId).then(setProgress);
    }
  }, [environment.db, orderId]);
  return progress;
}

/** Which order the truck loads for, and what it delivered so far. */
function OrderLine({ progress }: { progress: OrderAtDesk }) {
  const { t, i18n } = useTranslation();
  const { order } = progress;
  const amount = (value: number) => new Intl.NumberFormat(intlLocale(i18n.language), { minimumFractionDigits: 3, maximumFractionDigits: 3 }).format(value);
  return (
    <p className="rounded-lg bg-surface-muted p-3 font-medium">
      {t("field.desk.orderProgress", {
        reference: order.reference ?? "—", delivered: amount(progress.delivered), quantity: amount(Number(order.quantity)), unit: t(`field.desk.unit.${order.unit}`),
      })}
    </p>
  );
}

/** The customer of the open truck, once read; null for none or one the desk no longer has. */
function useCustomer(db: PassOneEnvironment["db"], customerId: string | null) {
  const [customer, setCustomer] = useState<CustomerRow | null>(null);
  useEffect(() => {
    if (customerId) {
      void db.customers.get(customerId).then((found) => { setCustomer(found ?? null); });
    }
  }, [db, customerId]);
  return customer;
}

/** The customer may not be served, and why. */
function CustomerBlocked({ customer }: { customer: CustomerRow }) {
  const { t } = useTranslation();
  return <p className="font-medium text-danger">{t("field.desk.customerBlocked", { name: customer.legalName, reason: customer.blockedReason ?? "" })}</p>;
}

/** Something was typed and it is not a weight. */
const isUnreadable = (typed: string, result: PassTwoResult | null) => typed.trim() !== "" && result === null;

/**
 * The second pass of an open truck (US-P3-WB-01): the first pass recalled, the weight with the weight field focused,
 * the indicator photo, and before signing the net with the server's refusals (shared vectors), the desk's warnings,
 * and a blocked customer's override (RULE-WB-07: who and why).
 */
export function PassTwo({ environment, open, truck, onSigned }: {
  environment: PassOneEnvironment; open: OpenTruckRecord; truck: TruckRow; onSigned: (ticket: DeskTicketRecord) => void;
}) {
  const { t, i18n } = useTranslation();
  const customer = useCustomer(environment.db, open.customerId);
  const [input, setInput] = useState<PassTwoInput>({ weight: "", photo: null, overrideBy: "", overrideReason: "" });
  const change = (values: Partial<PassTwoInput>) => { setInput((current) => ({ ...current, ...values })); };
  const blocked = customer?.blocked ? customer : null;
  const progress = useOrderAtDesk(environment, open.orderId);
  const result = withOrder(passTwoResult(open, truck, customer, input), progress);
  const first = new Intl.NumberFormat(intlLocale(i18n.language)).format(Number(open.firstPass.kg));

  return (
    <section aria-label={t("field.desk.passTwo")} className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-primary bg-surface p-4">
      <h2 className="text-2xl font-semibold">{t("field.desk.passTwoOf", { plate: open.plate })}</h2>
      <p>{t("field.desk.firstWas", { value: first, at: new Date(open.firstPass.at), direction: t(`field.desk.direction.${open.direction}`) })}</p>
      {progress && <OrderLine progress={progress} />}
      {blocked && <CustomerBlocked customer={blocked} />}
      <TextField autoFocus label={t("field.desk.weight")} description={t("field.desk.weightHint")} inputMode="numeric" autoComplete="off"
        value={input.weight} className="text-2xl" onChange={(e) => { change({ weight: e.target.value }); }}
        error={isUnreadable(input.weight, result) ? t("field.desk.weightInvalid") : undefined} />
      <IndicatorPhoto environment={environment} photo={input.photo} onPhoto={(photo) => { change({ photo }); }} />
      {blocked && <OverrideFields input={input} change={change} />}
      {result && <Outcome result={result} />}
      <PricePreview db={environment.db} userId={environment.userId} open={open} customer={customer} net={result?.check.net ?? null} />
      <TicketSigning environment={environment} sale={{ open, customer, result }} input={input} onSigned={onSigned} />
    </section>
  );
}
