import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { useCurrentTenant } from "../app/api";
import { useRecordDraft } from "../app/recordDraft";
import { VersionConflict } from "../app/VersionConflict";
import type { WorkOrder } from "./workOrders";
import { amountText, useSaveCosts } from "./workReports";

/** The states in which costs are entered: from the start of the work to its verification. */
const entering = new Set(["in_progress", "completed", "verified"]);

const given = (amount: number | string | null | undefined) => amount !== null && amount !== undefined;

/**
 * What the work cost (US-P4-MNT-10): shown to those who may see costs, entered by those who may write them. Whoever may
 * not gets no figure at all from the server, so nothing is drawn.
 */
export function WorkCostsPanel({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  const shown = {
    figures: given(order.totalCost),
    issued: (order.issuedParts ?? []).length > 0,
    entry: order.priceable && entering.has(order.status),
  };
  if (!Object.values(shown).includes(true)) {
    return null;
  }

  return (
    <section aria-label={t("portal.workOrders.costs")} className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">{t("portal.workOrders.costs")}</h2>
      {shown.figures && <CostFigures order={order} />}
      {shown.issued && <IssuedParts parts={order.issuedParts ?? []} />}
      {shown.entry && <CostsForm order={order} />}
    </section>
  );
}

function CostFigures({ order }: { order: WorkOrder }) {
  const { t, i18n } = useTranslation();
  const money = (value: number | string | null | undefined) =>
    value === null || value === undefined ? "—" : new Intl.NumberFormat(intlLocale(i18n.language), { style: "currency", currency: order.costCurrency ?? "EUR" }).format(Number(value));
  const rows: [string, string][] = [
    [t("portal.workOrders.labourCost", { hours: String(order.labourHours) }), money(order.labourCost)],
    [t("portal.workOrders.partsCost"), money(order.partsCost)],
    [t("portal.workOrders.externalCost"), money(order.externalCost)],
    [t("portal.workOrders.totalCost"), money(order.totalCost)],
  ];

  return (
    <dl className="grid max-w-md grid-cols-2 gap-x-6 gap-y-1">
      {rows.map(([label, value]) => (
        <div key={label} className="contents">
          <dt className="text-text-muted">{label}</dt>
          <dd className="text-end font-medium tabular-nums">{value}</dd>
        </div>
      ))}
    </dl>
  );
}

/** What the parts issued from stores cost, in the currency of each store: apart from the total, which is what was entered by hand. */
function IssuedParts({ parts }: { parts: NonNullable<WorkOrder["issuedParts"]> }) {
  const { t, i18n } = useTranslation();
  const costs = parts.map(({ currency, amount }) => new Intl.NumberFormat(intlLocale(i18n.language), { style: "currency", currency }).format(Number(amount)));
  return <p>{t("portal.workOrders.issuedParts", { cost: costs.join(" + ") })}</p>;
}

/** The three amounts as typed, and the request they make when each is right; null while one is wrong. */
function costsOf(draft: { rate: string; parts: string; external: string }, currency: string) {
  const rate = draft.rate.trim() === "" ? null : amountText(draft.rate);
  const parts = amountText(draft.parts);
  const external = amountText(draft.external);
  const wrong = { rate: draft.rate.trim() !== "" && rate === null, parts: parts === null, external: external === null };
  const body = wrong.rate || wrong.parts || wrong.external ? null : { currency, labourRate: rate, partsCost: parts, externalCost: external };
  return { wrong, body };
}

const typedCosts = (order: WorkOrder) => ({ rate: order.labourRate?.toString() ?? "", parts: order.partsCost?.toString() ?? "0", external: order.externalCost?.toString() ?? "0" });

function CostsForm({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  const { tenant } = useCurrentTenant();
  const currency = order.costCurrency ?? tenant?.currency ?? "EUR";
  const { draft, setDraft, version, accept } = useRecordDraft(order, (record) => typedCosts(record ?? order));
  const { wrong, body } = costsOf(draft, currency);
  const { save, conflict, keepMine, showTheirs } = useSaveCosts(order, { body, version, accept });
  const set = (key: keyof typeof draft) => (value: string) => { setDraft((d) => ({ ...d, [key]: value })); };

  return (
    <form noValidate aria-label={t("portal.workOrders.enterCosts")} className="grid max-w-xl items-end gap-4 md:grid-cols-3" onSubmit={(event) => {
      event.preventDefault();
      if (body) {
        save.mutate(undefined);
      }
    }}>
      <AmountField label={t("portal.workOrders.rateIn", { currency })} value={draft.rate} wrong={wrong.rate} onChange={set("rate")} />
      <AmountField label={t("portal.workOrders.partsIn", { currency })} value={draft.parts} wrong={wrong.parts} onChange={set("parts")} />
      <AmountField label={t("portal.workOrders.externalIn", { currency })} value={draft.external} wrong={wrong.external} onChange={set("external")} />
      {conflict && (
        <div className="md:col-span-3">
          <VersionConflict onKeepMine={() => void keepMine()} onShowTheirs={() => void showTheirs()} busy={save.isPending || body === null} />
        </div>
      )}
      <Button type="submit" className="md:col-span-3 md:justify-self-start" loading={save.isPending} disabled={body === null}>
        {t("portal.workOrders.saveCosts")}
      </Button>
    </form>
  );
}

function AmountField({ label, value, wrong, onChange }: { label: string; value: string; wrong: boolean; onChange: (value: string) => void }) {
  const { t } = useTranslation();
  return <TextField label={label} inputMode="decimal" value={value} error={wrong ? t("portal.workOrders.amountInvalid") : undefined} onChange={(event) => { onChange(event.currentTarget.value); }} />;
}
