import { useState, type SyntheticEvent } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, Dialog, EmptyState, PageHeader, SelectField, StatusChip, TextAreaField, TextField, useToast } from "@karry/ui";
import { useAccess, useCurrentTenant } from "../app/api";
import { todayIn, useSites } from "../sites/api";
import { TicketPdfPermission } from "../weighbridge/tickets";
import { useCustomers, useProducts } from "./api";
import { OrderNoteDialog } from "./OrderNoteDialog";
import {
  orderChip, OrdersManagePermission, orderStatuses, progressPercent, quantityText, useChangeOrder, useCloseOrder, useCreateOrder, useOrders,
  useSalesSettings, useSetTolerance, type OrderFilter, type OrderInput, type SalesOrder,
} from "./orders";

const all = "all";

/** Who and what an order names, by code; a dash for one no longer listed. */
function useNames() {
  const customers = useCustomers();
  const products = useProducts(true);
  return {
    customer: (id: string) => customers.data?.find((c) => c.id === id)?.code ?? "—",
    product: (id: string) => products.data?.find((p) => p.id === id)?.code ?? "—",
  };
}

/** Quantities to the kilogram, in the order's unit; days as the company reads them. */
function useOrderFormats() {
  const { t, i18n } = useTranslation();
  const locale = intlLocale(i18n.language);
  const number = new Intl.NumberFormat(locale, { minimumFractionDigits: 3, maximumFractionDigits: 3 });
  const day = new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeZone: "UTC" });
  return {
    quantity: (value: number | string, unit: string) => `${number.format(Number(value))} ${t(`portal.orders.unit.${unit}`)}`,
    window: (order: SalesOrder) => t("portal.orders.window", { from: day.format(new Date(`${order.deliverFrom}T00:00:00Z`)), to: day.format(new Date(`${order.deliverTo}T00:00:00Z`)) }),
  };
}

/** The order as people name it: the customer's reference, else its customer's code. */
const orderName = (order: SalesOrder, customer: string) => order.reference ?? customer;

const isOpen = (order: SalesOrder) => order.status === "open" || order.status === "in_progress";

/** What delivered is of the order, and a warning past the tolerance (the desk warns too; nothing is refused). */
function Progress({ order }: { order: SalesOrder }) {
  const { t } = useTranslation();
  const formats = useOrderFormats();
  return (
    <div className="flex flex-col items-start gap-1">
      <span>{t("portal.orders.progress", { delivered: formats.quantity(order.delivered, order.unit), percent: progressPercent(order) })}</span>
      {order.overTolerance && <StatusChip status="warning">{t("portal.orders.overTolerance")}</StatusChip>}
    </div>
  );
}

type Action = "change" | "fulfil" | "cancel" | "note";

/** What can be done with an order: its day's delivery note, and what a manager may still change. */
function OrderActions({ order, choose }: { order: SalesOrder; choose: (action: Action) => void }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  return (
    <div className="flex flex-wrap gap-2">
      {can(TicketPdfPermission) && <Button variant="secondary" onClick={() => { choose("note"); }}>{t("portal.orders.note.action")}</Button>}
      <ManageActions order={order} choose={choose} />
    </div>
  );
}

/** The actions on an open order, for a person who manages orders. */
function ManageActions({ order, choose }: { order: SalesOrder; choose: (action: Action) => void }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  if (!isOpen(order) || !can(OrdersManagePermission)) {
    return null;
  }

  return (
    <>
      {(["change", "fulfil", "cancel"] as const).map((action) => (
        <Button key={action} variant="secondary" onClick={() => { choose(action); }}>{t(`portal.orders.${action}`)}</Button>
      ))}
    </>
  );
}

function OrdersTable({ filter, choose }: { filter: OrderFilter; choose: (order: SalesOrder, action: Action) => void }) {
  const { t } = useTranslation();
  const orders = useOrders(filter);
  const names = useNames();
  const formats = useOrderFormats();
  return (
    <DataTable<SalesOrder>
      caption={t("portal.orders.table")}
      rows={orders.data ?? []}
      rowKey={(order) => order.id}
      loading={orders.isPending}
      empty={<EmptyState title={t("portal.orders.empty")} />}
      columns={[
        { key: "order", header: t("portal.orders.order"), cell: (order) => <span translate="no">{order.reference ?? "—"}</span> },
        { key: "customer", header: t("portal.orders.customer"), cell: (order) => <span translate="no">{names.customer(order.customerId)}</span> },
        { key: "product", header: t("portal.orders.product"), cell: (order) => <span translate="no">{names.product(order.productId)}</span> },
        { key: "window", header: t("portal.orders.delivery"), cell: (order) => formats.window(order) },
        { key: "ordered", header: t("portal.orders.ordered"), cell: (order) => formats.quantity(order.quantity, order.unit) },
        { key: "delivered", header: t("portal.orders.delivered"), cell: (order) => <Progress order={order} /> },
        { key: "status", header: t("portal.orders.status"), cell: (order) => <StatusChip status={orderChip[order.status] ?? "pending"}>{t(`portal.orders.state.${order.status}`)}</StatusChip> },
        { key: "actions", header: t("portal.orders.actions"), cell: (order) => <OrderActions order={order} choose={(action) => { choose(order, action); }} /> },
      ]}
    />
  );
}

/** Marking fulfilled or cancelling (with a reason) closes the order for good: the desks stop offering it. */
function CloseDialog({ order, action, onClose }: { order: SalesOrder; action: "fulfil" | "cancel"; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const names = useNames();
  const close = useCloseOrder(order);
  const [reason, setReason] = useState("");
  const confirm = () => {
    close.mutate(action === "fulfil" ? { action } : { action, reason }, {
      onSuccess: () => { toast({ status: "ok", title: t(`portal.orders.done.${action}`) }); onClose(); },
    });
  };

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { onClose(); } }}
      title={t(`portal.orders.${action}Title`, { name: orderName(order, names.customer(order.customerId)) })}
      description={t(`portal.orders.${action}Hint`)}
      closeLabel={t("common.close")}
      footer={(
        <>
          <Button variant="secondary" onClick={onClose}>{t("portal.orders.back")}</Button>
          <Button loading={close.isPending} disabled={action === "cancel" && reason.trim() === ""} onClick={confirm}>{t(`portal.orders.${action}`)}</Button>
        </>
      )}
    >
      {action === "cancel" && (
        <TextAreaField label={t("portal.orders.cancelReason")} value={reason} maxLength={500} onChange={(event) => { setReason(event.currentTarget.value); }} />
      )}
    </Dialog>
  );
}

interface TermsDraft { quantity: string; from: string; to: string; reference: string }

const draftOf = (order: SalesOrder | null, today: string): TermsDraft => ({
  quantity: order ? String(order.quantity) : "", from: order?.deliverFrom ?? today, to: order?.deliverTo ?? today, reference: order?.reference ?? "",
});

/** The terms both forms share: quantity, delivery window, the customer's reference. */
function TermsFields({ draft, set, checked }: { draft: TermsDraft; set: (next: Partial<TermsDraft>) => void; checked: boolean }) {
  const { t } = useTranslation();
  const badQuantity = checked && quantityText(draft.quantity) === null;
  return (
    <>
      <TextField label={t("portal.orders.quantity")} description={t("portal.orders.quantityHint")} inputMode="decimal" value={draft.quantity}
        error={badQuantity ? t("portal.orders.quantityInvalid") : undefined} onChange={(event) => { set({ quantity: event.currentTarget.value }); }} />
      <TextField label={t("portal.orders.from")} type="date" value={draft.from} onChange={(event) => { set({ from: event.currentTarget.value }); }} />
      <TextField label={t("portal.orders.to")} type="date" min={draft.from} value={draft.to} onChange={(event) => { set({ to: event.currentTarget.value }); }} />
      <TextField label={t("portal.orders.reference")} maxLength={60} value={draft.reference} onChange={(event) => { set({ reference: event.currentTarget.value }); }} />
    </>
  );
}

const termsBody = (draft: TermsDraft): OrderInput => ({
  quantity: quantityText(draft.quantity), deliverFrom: draft.from, deliverTo: draft.to, reference: draft.reference.trim() || null,
});

/** New terms on the version read: a change made by someone else since is a conflict the error dialog explains. */
function ChangeDialog({ order, onClose }: { order: SalesOrder; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const names = useNames();
  const change = useChangeOrder(order);
  const [draft, setDraft] = useState(() => draftOf(order, order.deliverFrom));
  const [checked, setChecked] = useState(false);
  const save = () => {
    setChecked(true);
    if (quantityText(draft.quantity) !== null) {
      change.mutate({ ...termsBody(draft), productId: order.productId }, {
        onSuccess: () => { toast({ status: "ok", title: t("portal.orders.changed") }); onClose(); },
      });
    }
  };

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { onClose(); } }}
      title={t("portal.orders.changeTitle", { name: orderName(order, names.customer(order.customerId)) })}
      description={t("portal.orders.changeHint")}
      closeLabel={t("common.close")}
      footer={(
        <>
          <Button variant="secondary" onClick={onClose}>{t("portal.orders.back")}</Button>
          <Button loading={change.isPending} onClick={save}>{t("portal.orders.save")}</Button>
        </>
      )}
    >
      <div className="flex flex-col gap-4">
        <TermsFields draft={draft} set={(next) => { setDraft((current) => ({ ...current, ...next })); }} checked={checked} />
      </div>
    </Dialog>
  );
}

/** Who and what a new order is for: chosen once, kept on every change. */
function PartiesFields({ parties, set }: { parties: Parties; set: (next: Partial<Parties>) => void }) {
  const { t } = useTranslation();
  const sites = useSites();
  const customers = useCustomers("active");
  const products = useProducts();
  return (
    <>
      <SelectField label={t("portal.orders.customer")} placeholder={t("portal.orders.choose")} value={parties.customerId} onValueChange={(customerId) => { set({ customerId }); }}
        options={(customers.data ?? []).map((c) => ({ value: c.id, label: `${c.code} — ${c.legalName}` }))} />
      <SelectField label={t("portal.orders.site")} placeholder={t("portal.orders.choose")} value={parties.siteId} onValueChange={(siteId) => { set({ siteId }); }}
        options={(sites.data ?? []).map((s) => ({ value: s.id, label: s.name }))} />
      <SelectField label={t("portal.orders.product")} placeholder={t("portal.orders.choose")} value={parties.productId} onValueChange={(productId) => { set({ productId }); }}
        options={(products.data ?? []).map((p) => ({ value: p.id, label: `${p.code} — ${p.name}` }))} />
    </>
  );
}

interface Parties { customerId: string; siteId: string; productId: string }

const noParties: Parties = { customerId: "", siteId: "", productId: "" };

const chosen = (parties: Parties) => Object.values(parties).every((id) => id !== "");

/** A new order (US-P3-SAL-03 AC1): its quantity is in the customer's invoicing unit, which the server takes from the customer. */
function NewOrder() {
  const { t } = useTranslation();
  const toast = useToast();
  const { tenant } = useCurrentTenant();
  const today = todayIn(tenant?.timeZone ?? "UTC");
  const create = useCreateOrder();
  const [parties, setParties] = useState(noParties);
  const [draft, setDraft] = useState(() => draftOf(null, today));
  const [checked, setChecked] = useState(false);
  const ready = chosen(parties) && quantityText(draft.quantity) !== null;

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    setChecked(true);
    if (ready) {
      create.mutate({ ...parties, ...termsBody(draft) }, {
        onSuccess: () => {
          toast({ status: "ok", title: t("portal.orders.created") });
          setDraft(draftOf(null, today));
          setChecked(false);
        },
      });
    }
  };

  return (
    <form noValidate onSubmit={submit}>
      <Card>
        <div className="flex flex-col gap-4">
          <h2 className="text-lg font-semibold">{t("portal.orders.new")}</h2>
          <p className="text-text-muted">{t("portal.orders.newHint")}</p>
          <div className="grid gap-4 md:grid-cols-3">
            <PartiesFields parties={parties} set={(next) => { setParties((current) => ({ ...current, ...next })); }} />
            <TermsFields draft={draft} set={(next) => { setDraft((current) => ({ ...current, ...next })); }} checked={checked} />
          </div>
          {checked && !chosen(parties) && <p role="alert" className="font-semibold text-danger">{t("portal.orders.partiesRequired")}</p>}
          <div>
            <Button type="submit" loading={create.isPending}>{t("portal.orders.create")}</Button>
          </div>
        </div>
      </Card>
    </form>
  );
}

/** A percent from 0 to 100 with one decimal at most, as the API takes it. */
const percentText = (text: string) => {
  const value = text.trim().replace(",", ".");
  return /^\d{1,3}(\.\d)?$/.test(value) && Number(value) <= 100 ? value : null;
};

/** The company's over-delivery tolerance: read by everyone who reads orders, set by those who manage them. */
function ToleranceSetting() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const toast = useToast();
  const settings = useSalesSettings();
  const setTolerance = useSetTolerance();
  const [typed, setTyped] = useState<string | null>(null);
  const shown = typed ?? (settings.data ? String(settings.data.orderTolerancePercent) : "");
  const bad = typed !== null && percentText(typed) === null;
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const percent = percentText(shown);
    if (percent !== null) {
      setTolerance.mutate(percent, { onSuccess: () => { toast({ status: "ok", title: t("portal.orders.tolerance.saved") }); setTyped(null); } });
    }
  };

  return (
    <form noValidate onSubmit={save}>
      <Card>
        <div className="flex flex-col gap-4">
          <h2 className="text-lg font-semibold">{t("portal.orders.tolerance.title")}</h2>
          <p className="text-text-muted">{t("portal.orders.tolerance.hint")}</p>
          <div className="max-w-xs">
            <TextField label={t("portal.orders.tolerance.percent")} inputMode="decimal" value={shown} readOnly={!can(OrdersManagePermission)}
              error={bad ? t("portal.orders.tolerance.invalid") : undefined} onChange={(event) => { setTyped(event.currentTarget.value); }} />
          </div>
          {can(OrdersManagePermission) && (
            <div>
              <Button type="submit" disabled={bad} loading={setTolerance.isPending}>{t("portal.orders.tolerance.save")}</Button>
            </div>
          )}
        </div>
      </Card>
    </form>
  );
}

interface Acting { order: SalesOrder; action: Action }

/** The dialog of the chosen action. */
function ActionDialog({ acting, onClose }: { acting: Acting; onClose: () => void }) {
  const names = useNames();
  if (acting.action === "note") {
    return <OrderNoteDialog order={acting.order} name={orderName(acting.order, names.customer(acting.order.customerId))} onClose={onClose} />;
  }

  return acting.action === "change"
    ? <ChangeDialog order={acting.order} onClose={onClose} />
    : <CloseDialog order={acting.order} action={acting.action} onClose={onClose} />;
}

/**
 * Sales orders (P3.6 slice 7, US-P3-SAL-03): what each customer ordered at a site, what the weighbridge delivered
 * against it (reversals included), and a warning past the company's tolerance. A person marks an order fulfilled or
 * cancels it; it never closes by itself.
 */
export function OrdersPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const sites = useSites();
  const [siteId, setSiteId] = useState(all);
  const [status, setStatus] = useState<(typeof orderStatuses)[number]>("open");
  const [acting, setActing] = useState<Acting | null>(null);
  const filter: OrderFilter = { status, ...(siteId === all ? {} : { siteId }) };

  return (
    <div className="flex flex-col gap-6">
      <PageHeader title={t("portal.orders.title")} description={t("portal.orders.description")} />
      <Card>
        <div className="flex flex-col gap-4">
          <div className="grid max-w-2xl gap-4 md:grid-cols-2">
            <SelectField label={t("portal.orders.siteFilter")} value={siteId} onValueChange={setSiteId}
              options={[{ value: all, label: t("portal.orders.allSites") }, ...(sites.data ?? []).map((s) => ({ value: s.id, label: s.name }))]} />
            <SelectField label={t("portal.orders.status")} value={status} onValueChange={(value) => { setStatus(value as typeof status); }}
              options={orderStatuses.map((value) => ({ value, label: t(`portal.orders.state.${value}`) }))} />
          </div>
          <OrdersTable filter={filter} choose={(order, action) => { setActing({ order, action }); }} />
        </div>
      </Card>
      {can(OrdersManagePermission) && <NewOrder />}
      <ToleranceSetting />
      {acting && <ActionDialog key={`${acting.order.id}-${acting.action}`} acting={acting} onClose={() => { setActing(null); }} />}
    </div>
  );
}
