import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState, type ChangeEvent, type ReactNode, type SyntheticEvent } from "react";
import { ApiError } from "@karry/api-client";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Checkbox, DataTable, EmptyState, PageHeader, PageSkeleton, SelectField, StatusChip, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useCurrentTenant, useWithStepUp } from "../app/api";
import { VersionConflict } from "../app/VersionConflict";
import { handlesVersionConflict, isVersionConflict } from "../app/conflicts";
import { useRecordDraft, type VersionedRecord } from "../app/recordDraft";
import { useMaterials } from "../materials/api";
import { Trail } from "../shell/Trail";
import { todayIn, useSites } from "../sites/api";
import {
  customerKey, customersKey, CustomersManagePermission, PricesManagePermission, priceListsKey, priceText, productKey, productsKey, ProductsManagePermission,
  saleUnits, useCustomers, usePriceLists, useProducts, type Customer, type CustomerInput, type PriceList, type PriceListInput, type PriceQuote, type Product,
  type ProductInput,
} from "./api";

const card = "flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6";
const link = "font-semibold text-primary underline-offset-4 hover:underline";

interface SavedRecord { id: string }

interface RecordRequests<R> {
  create: () => Promise<R | undefined>;
  update: (record: R, header: { "If-Match"?: string }) => Promise<R | undefined>;
  read: (record: R) => Promise<R | undefined>;
}

/** Saving a record (a new one is created, a known one updated from the version it was read at) and re-reading it. */
function recordCalls<R extends SavedRecord>(record: R | null, { create, update, read }: RecordRequests<R>) {
  const send = async (ifMatch: string | undefined) => record ? update(record, ifMatch ? { "If-Match": ifMatch } : {}) : create();
  const latest = async () => record ? read(record) : undefined;
  return { send, latest };
}

interface RecordPlace {
  listKey: readonly unknown[];
  recordKey: (id: string) => readonly unknown[];
  open: (navigate: ReturnType<typeof useNavigate>, id: string) => Promise<void>;
}

/** The lists and the record's cache after a save, and the new record's page. */
function useRecordCache<R extends SavedRecord>({ listKey, recordKey, open }: RecordPlace) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const refresh = async (saved: R) => {
    await queryClient.invalidateQueries({ queryKey: listKey });
    queryClient.setQueryData(recordKey(saved.id), saved);
  };
  const opened = (created: R) => open(navigate, created.id);
  return { refresh, opened };
}

/** After a change of the price lists: read them again and say what was done. */
function usePriceListsChanged() {
  const queryClient = useQueryClient();
  const toast = useToast();
  return async (title: string) => {
    await queryClient.invalidateQueries({ queryKey: priceListsKey });
    toast({ status: "ok", title });
  };
}

function useFormats() {
  const { i18n } = useTranslation();
  const locale = intlLocale(i18n.language);
  return {
    money: (amount: number | string, currency: string) => new Intl.NumberFormat(locale, { style: "currency", currency, maximumFractionDigits: 4 }).format(Number(amount)),
    date: (value: string) => new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeZone: "UTC" }).format(new Date(`${value}T00:00:00Z`)),
  };
}

type Api = ReturnType<typeof useApi>;

/** An input's change handler that hands its text to `set`. */
const onText = (set: (value: string) => void) => (event: ChangeEvent<HTMLInputElement>) => { set(event.target.value); };

/** The same, in capitals: codes and currencies. */
const onCode = (set: (value: string) => void) => onText((value) => { set(value.toUpperCase()); });

/** What a form needs of `useVersionedSave`. */
interface Saving {
  save: { isPending: boolean; mutate: (expected: string | undefined) => void };
  conflict: boolean;
  keepMine: () => Promise<void>;
  showTheirs: () => Promise<void>;
}

/** A versioned record's form: its fields, the conflict notice (H-C1), and the save button for people who may edit. */
function VersionedForm({ saving, editable, label, children }: { saving: Saving; editable: boolean; label: string; children: ReactNode }) {
  const { save, conflict, keepMine, showTheirs } = saving;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    save.mutate(undefined);
  };
  return (
    <form className={card} noValidate onSubmit={submit}>
      {children}
      {conflict && <VersionConflict busy={save.isPending} onKeepMine={() => void keepMine()} onShowTheirs={() => void showTheirs()} />}
      {editable && (
        <div>
          <Button type="submit" loading={save.isPending}>{label}</Button>
        </div>
      )}
    </form>
  );
}

/** A record's code: typed once, in capitals, then fixed. */
function CodeField({ isNew, hint, code, setCode, editable }: { isNew: boolean; hint: string; code: string; setCode: (code: string) => void; editable: boolean }) {
  const { t } = useTranslation();
  return (
    <TextField
      label={t("portal.sales.code")}
      description={isNew ? hint : t("portal.sales.codeFixed")}
      value={code}
      required
      disabled={!isNew || !editable}
      onChange={onCode(setCode)}
    />
  );
}

/** A price, or the "hidden" mark when the caller's role may not read it. */
function Price({ amount, currency }: { amount: number | string | null | undefined; currency: string }) {
  const { money } = useFormats();
  return amount === undefined || amount === null ? <Hidden /> : money(amount, currency);
}

interface VersionedSave<R extends VersionedRecord> {
  record: R | null;
  version: string | undefined;
  accept: (saved: R) => void;
  /** Creates the record (none yet) or updates it, sending `If-Match` when a version is known. */
  send: (ifMatch: string | undefined) => Promise<R | undefined>;
  latest: () => Promise<R | undefined>;
  /** After a save or when showing theirs: the lists and the record's cache. */
  refresh: (saved: R) => Promise<void>;
  /** After a new record is created: its page. */
  opened: (created: R) => Promise<void>;
}

/**
 * Saves a form's record with the version its draft was filled from (H-C1). When someone else saved meanwhile the save is
 * refused and the form offers to keep mine (saved over the latest version) or to show theirs.
 */
function useVersionedSave<R extends VersionedRecord>({ record, version, accept, send, latest, refresh, opened }: VersionedSave<R>) {
  const { t } = useTranslation();
  const withStepUp = useWithStepUp();
  const toast = useToast();
  const [conflict, setConflict] = useState(false);

  const saved = async (result: R | undefined) => {
    if (!result) {
      return;
    }

    accept(result);
    setConflict(false);
    await refresh(result);
    toast({ status: "ok", title: t("portal.sales.saved") });
    if (!record) {
      await opened(result);
    }
  };

  const save = useMutation({
    meta: handlesVersionConflict,
    mutationFn: async (expected?: string) => withStepUp(async () => send(expected ?? version)),
    onError: (error) => { setConflict(isVersionConflict(error)); },
    onSuccess: saved,
  });

  const keepMine = async () => {
    const current = await latest();
    if (current) {
      save.mutate(current.version);
    }
  };
  const showTheirs = async () => {
    const current = await latest();
    if (current) {
      accept(current);
      setConflict(false);
      await refresh(current);
    }
  };

  return { save, conflict, keepMine, showTheirs };
}

function Hidden() {
  const { t } = useTranslation();
  return <span title={t("portal.sales.hiddenByPolicy")} aria-label={t("portal.sales.hiddenByPolicy")}>•••</span>;
}

// ── Customers ────────────────────────────────────────────────────────────────────────────────────────────────────

/** The company's customers (US-P3-SAL-01): search by code, name or tax ID; blocked ones show their reason. */
export function CustomersPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [status, setStatus] = useState<"" | "active" | "blocked">("");
  const [search, setSearch] = useState("");
  const customers = useCustomers(status, search);

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.sales.customers.title")}
        actions={can(CustomersManagePermission) && (
          <Button asChild>
            <Link to="/settings/customers/new">{t("portal.sales.customers.new")}</Link>
          </Button>
        )}
      />
      <div className="grid gap-4 md:grid-cols-3">
        <TextField label={t("portal.sales.customers.search")} value={search} onChange={(e) => { setSearch(e.target.value); }} />
        <SelectField
          label={t("portal.sales.status")}
          value={status || "all"}
          onValueChange={(value) => { setStatus(value === "all" ? "" : value as "active" | "blocked"); }}
          options={[
            { value: "all", label: t("portal.sales.status.all") },
            { value: "active", label: t("portal.sales.status.active") },
            { value: "blocked", label: t("portal.sales.status.blocked") },
          ]}
        />
      </div>
      <DataTable<Customer>
        caption={t("portal.sales.customers.title")}
        rows={customers.data ?? []}
        rowKey={(customer) => customer.id}
        loading={customers.isPending && customers.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.sales.customers.none")} />}
        columns={[
          { key: "code", header: t("portal.sales.code"), cell: (customer) => <span translate="no">{customer.code}</span> },
          {
            key: "name",
            header: t("portal.sales.customers.legalName"),
            cell: (customer) => (
              <Link to="/settings/customers/$customerId" params={{ customerId: customer.id }} className={link} translate="no">{customer.legalName}</Link>
            ),
          },
          { key: "taxId", header: t("portal.sales.customers.taxId"), cell: (customer) => <span translate="no">{customer.taxId ?? "—"}</span> },
          { key: "basis", header: t("portal.sales.customers.basis"), cell: (customer) => t(`portal.sales.unit.${customer.basis}`) },
          { key: "status", header: t("portal.sales.status"), cell: (customer) => <CustomerStatus customer={customer} /> },
        ]}
      />
    </div>
  );
}

function CustomerStatus({ customer }: { customer: Customer }) {
  const { t } = useTranslation();
  return customer.status === "active"
    ? <StatusChip status="ok">{t("portal.sales.status.active")}</StatusChip>
    : <StatusChip status="error">{t("portal.sales.status.blocked")}</StatusChip>;
}

/** One customer, or a new one. */
export function CustomerPage({ customerId }: { customerId?: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const customer = useQuery({
    queryKey: customerKey(customerId ?? "new"),
    queryFn: async () => (await api.GET("/api/v1/sales/customers/{customerId}", { params: { path: { customerId: customerId ?? "" } } })).data ?? null,
    enabled: customerId !== undefined,
  });

  if (customerId !== undefined && customer.isPending) {
    return <PageSkeleton />;
  }

  if (customerId !== undefined && !customer.data) {
    return <EmptyState icon={SearchX} title={t("portal.notFound")} />;
  }

  return (
    <div className="flex max-w-4xl flex-col gap-8">
      <CustomerForm key={customer.data?.id ?? "new"} customer={customer.data ?? null} />
      {customer.data && <Blocking customer={customer.data} />}
    </div>
  );
}

interface CustomerDraft {
  legalName: string;
  taxId: string;
  paymentTermsDays: string;
  basis: string;
  line1: string;
  city: string;
  country: string;
  contactName: string;
  contactPhone: string;
  contactEmail: string;
  sites: string[];
}

type CustomerAddress = Customer["addresses"][number];
type CustomerContact = Customer["contacts"][number];

const addressDraft = (address: CustomerAddress | undefined) => ({ line1: address?.line1 ?? "", city: address?.city ?? "", country: address?.country ?? "" });

const contactDraft = (contact: CustomerContact | undefined) => ({ contactName: contact?.name ?? "", contactPhone: contact?.phone ?? "", contactEmail: contact?.email ?? "" });

/** The form's draft of a customer (the first address and contact; a new customer pays at 30 days, by the tonne). */
function customerDraft(customer: Customer | null): CustomerDraft {
  if (!customer) {
    return { legalName: "", taxId: "", paymentTermsDays: "30", basis: "t", ...addressDraft(undefined), ...contactDraft(undefined), sites: [] };
  }

  return {
    legalName: customer.legalName, taxId: customer.taxId ?? "", paymentTermsDays: String(customer.paymentTermsDays), basis: customer.basis,
    ...addressDraft(customer.addresses[0]), ...contactDraft(customer.contacts[0]), sites: [...customer.allowedSiteIds],
  };
}

/** The first address the form edits, when any part of it is filled. */
function firstAddress(draft: CustomerDraft) {
  const filled = [draft.line1, draft.city, draft.country].some((part) => part.trim() !== "");
  return filled ? [{ kind: "billing", line1: draft.line1, line2: null, city: draft.city, region: null, postalCode: null, country: draft.country }] : [];
}

/** The first contact the form edits, when it has a name. */
function firstContact(draft: CustomerDraft) {
  return draft.contactName.trim() ? [{ name: draft.contactName, role: null, phone: draft.contactPhone || null, email: draft.contactEmail || null }] : [];
}

interface CustomerBodyParts {
  customer: Customer | null;
  code: string;
  draft: CustomerDraft;
  /** The credit limit as typed; null when it is masked (then not sent: left out = kept). */
  limit: string | null;
  currency: string;
}

/** The first address and contact are edited here; any others are kept as they are. */
function customerBody({ customer, code, draft, limit, currency }: CustomerBodyParts): CustomerInput {
  return {
    code: customer ? null : code, legalName: draft.legalName, taxId: draft.taxId || null, paymentTermsDays: Number(draft.paymentTermsDays), basis: draft.basis,
    addresses: [...firstAddress(draft), ...(customer?.addresses.slice(1) ?? [])],
    contacts: [...firstContact(draft), ...(customer?.contacts.slice(1) ?? [])],
    allowedSiteIds: draft.sites,
    creditLimit: limit === null ? null : { amount: limit.trim() ? priceText(limit) : null, currency },
  };
}

/** Creating, updating and re-reading a customer. */
function customerCalls(api: Api, customer: Customer | null, body: () => CustomerInput) {
  return recordCalls(customer, {
    create: async () => (await api.POST("/api/v1/sales/customers", { body: body() })).data,
    update: async ({ id }, header) => (await api.PUT("/api/v1/sales/customers/{customerId}", { params: { path: { customerId: id }, header }, body: body() })).data,
    read: async ({ id }) => (await api.GET("/api/v1/sales/customers/{customerId}", { params: { path: { customerId: id } } })).data,
  });
}

/** Where a saved customer is cached, and its page. */
const customerPlace: RecordPlace = {
  listKey: customersKey, recordKey: customerKey, open: (navigate, id) => navigate({ to: "/settings/customers/$customerId", params: { customerId: id } }),
};

type SetCustomerField = (key: keyof Omit<CustomerDraft, "sites">, value: string) => void;

/** The credit limit as typed. A sensitive field: masked for some roles, then neither shown nor sent (left out = kept). */
function useCreditLimit(customer: Customer | null, tenantCurrency: string | null | undefined) {
  const masked = customer?.maskedFields?.includes("creditLimit") ?? false;
  const [value, setValue] = useState(customer?.creditLimit ? String(customer.creditLimit.amount) : "");
  const currency = customer?.creditLimit?.currency ?? tenantCurrency ?? "EUR";
  return { masked, value, setValue, currency, sent: masked ? null : value };
}

function CreditLimitField({ limit }: { limit: ReturnType<typeof useCreditLimit> }) {
  const { t } = useTranslation();
  if (limit.masked) {
    return <p className="self-end text-text-muted">{t("portal.sales.customers.creditLimit")}: <Hidden /></p>;
  }

  return (
    <TextField
      label={`${t("portal.sales.customers.creditLimit")} (${limit.currency})`}
      description={t("portal.sales.customers.creditLimitHint")}
      inputMode="decimal"
      value={limit.value}
      onChange={onText(limit.setValue)}
    />
  );
}

function CustomerForm({ customer }: { customer: Customer | null }) {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const { tenant } = useCurrentTenant();
  const editable = can(CustomersManagePermission);
  const [code, setCode] = useState(customer?.code ?? "");
  const { draft, setDraft, version, accept } = useRecordDraft(customer, customerDraft);
  const set: SetCustomerField = (key, value) => { setDraft((current) => ({ ...current, [key]: value })); };
  const limit = useCreditLimit(customer, tenant?.currency);
  const calls = customerCalls(api, customer, () => customerBody({ customer, code, draft, limit: limit.sent, currency: limit.currency }));
  const saving = useVersionedSave({ record: customer, version, accept, ...calls, ...useRecordCache<Customer>(customerPlace) });

  return (
    <div className="flex flex-col gap-6">
      <CustomerHeader customer={customer} editable={editable} />

      <VersionedForm saving={saving} editable={editable} label={customer ? t("portal.sales.save") : t("portal.sales.customers.create")}>
        <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-3">
          <CodeField isNew={customer === null} hint={t("portal.sales.customers.codeHint")} code={code} setCode={setCode} editable={editable} />
          <CustomerTerms draft={draft} set={set} editable={editable} />
          <CreditLimitField limit={limit} />
        </fieldset>

        <CustomerAddressAndContact draft={draft} set={set} editable={editable} />
        <CustomerSites draft={draft} setDraft={setDraft} editable={editable} />
      </VersionedForm>
    </div>
  );
}

function CustomerHeader({ customer, editable }: { customer: Customer | null; editable: boolean }) {
  const { t } = useTranslation();
  return (
    <PageHeader
      breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }, { to: "/settings/customers", label: t("portal.sales.customers.title") }]} />}
      title={customer ? customer.legalName : t("portal.sales.customers.new")}
      titleTranslate={customer ? "no" : undefined}
      status={customer && <CustomerStatus customer={customer} />}
    >
      {customer?.status === "blocked" && <p className="font-semibold text-danger">{t("portal.sales.customers.blockedBecause", { reason: customer.blockedReason ?? "" })}</p>}
      {!editable && <p className="text-text-muted">{t("portal.sales.readOnly")}</p>}
    </PageHeader>
  );
}

interface CustomerFieldsProps {
  draft: CustomerDraft;
  set: SetCustomerField;
  editable: boolean;
}

function CustomerTerms({ draft, set, editable }: CustomerFieldsProps) {
  const { t } = useTranslation();
  return (
    <>
      <TextField label={t("portal.sales.customers.legalName")} value={draft.legalName} required onChange={(e) => { set("legalName", e.target.value); }} />
      <TextField label={t("portal.sales.customers.taxId")} value={draft.taxId} onChange={(e) => { set("taxId", e.target.value); }} />
      <TextField label={t("portal.sales.customers.paymentTerms")} inputMode="numeric" value={draft.paymentTermsDays} onChange={(e) => { set("paymentTermsDays", e.target.value); }} />
      <SelectField
        label={t("portal.sales.customers.basis")}
        value={draft.basis}
        onValueChange={(value) => { set("basis", value); }}
        options={saleUnits.map((value) => ({ value, label: t(`portal.sales.unit.${value}`) }))}
        disabled={!editable}
      />
    </>
  );
}

function CustomerAddressAndContact({ draft, set, editable }: CustomerFieldsProps) {
  const { t } = useTranslation();
  return (
    <>
      <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-3">
        <legend className="mb-2 text-lg font-semibold">{t("portal.sales.customers.billingAddress")}</legend>
        <TextField label={t("portal.sales.customers.addressLine")} value={draft.line1} onChange={(e) => { set("line1", e.target.value); }} />
        <TextField label={t("portal.sales.customers.city")} value={draft.city} onChange={(e) => { set("city", e.target.value); }} />
        <TextField label={t("portal.sales.customers.country")} value={draft.country} onChange={(e) => { set("country", e.target.value.toUpperCase()); }} />
      </fieldset>

      <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-3">
        <legend className="mb-2 text-lg font-semibold">{t("portal.sales.customers.contact")}</legend>
        <TextField label={t("portal.sales.customers.contactName")} value={draft.contactName} onChange={(e) => { set("contactName", e.target.value); }} />
        <TextField label={t("portal.sales.customers.contactPhone")} value={draft.contactPhone} onChange={(e) => { set("contactPhone", e.target.value); }} />
        <TextField label={t("portal.sales.customers.contactEmail")} type="email" value={draft.contactEmail} onChange={(e) => { set("contactEmail", e.target.value); }} />
      </fieldset>
    </>
  );
}

const toggled = (ids: string[], id: string, on: boolean) => (on ? [...ids, id] : ids.filter((other) => other !== id));

function CustomerSites({ draft, setDraft, editable }: { draft: CustomerDraft; setDraft: (update: (current: CustomerDraft) => CustomerDraft) => void; editable: boolean }) {
  const { t } = useTranslation();
  const sites = useSites();
  return (
    <fieldset disabled={!editable} className="flex flex-col gap-2">
      <legend className="mb-2 text-lg font-semibold">{t("portal.sales.customers.sites")}</legend>
      <p className="text-text-muted">{t("portal.sales.customers.sitesHint")}</p>
      <div className="flex flex-wrap gap-4">
        {(sites.data ?? []).map((site) => (
          <Checkbox
            key={site.id}
            label={site.name}
            checked={draft.sites.includes(site.id)}
            onChange={(e) => {
              const checked = e.target.checked;
              setDraft((current) => ({ ...current, sites: toggled(current.sites, site.id, checked) }));
            }}
          />
        ))}
      </div>
    </fieldset>
  );
}

/** US-P3-SAL-01 AC2: a blocked customer gets no new ticket; the reason is what the weighmaster reads. */
function Blocking({ customer }: { customer: Customer }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const { can } = useAccess();
  const [reason, setReason] = useState("");
  const [checked, setChecked] = useState(false);

  const act = useMutation({
    mutationFn: async (action: "block" | "unblock") => withStepUp(async () => action === "block"
      ? (await api.POST("/api/v1/sales/customers/{customerId}/block", { params: { path: { customerId: customer.id } }, body: { reason } })).data
      : (await api.POST("/api/v1/sales/customers/{customerId}/unblock", { params: { path: { customerId: customer.id } } })).data),
    onSuccess: async (saved, action) => {
      if (saved) {
        setReason("");
        setChecked(false);
        await queryClient.invalidateQueries({ queryKey: customersKey });
        queryClient.setQueryData(customerKey(saved.id), saved);
        toast({ status: "ok", title: t(action === "block" ? "portal.sales.customers.blocked" : "portal.sales.customers.unblocked") });
      }
    },
  });

  if (!can(CustomersManagePermission)) {
    return null;
  }

  if (customer.status === "blocked") {
    return (
      <div>
        <Button loading={act.isPending} onClick={() => { act.mutate("unblock"); }}>{t("portal.sales.customers.unblock")}</Button>
      </div>
    );
  }

  const missing = checked && reason.trim() === "";
  return (
    <form className={card} noValidate onSubmit={(event) => { event.preventDefault(); setChecked(true); if (reason.trim()) { act.mutate("block"); } }}>
      <h2 className="text-lg font-semibold">{t("portal.sales.customers.block")}</h2>
      <TextField
        label={t("portal.sales.customers.blockReason")}
        description={t("portal.sales.customers.blockReasonHint")}
        value={reason}
        required
        error={missing ? t("portal.sales.customers.blockReasonRequired") : undefined}
        onChange={(e) => { setReason(e.target.value); }}
      />
      <div>
        <Button type="submit" variant="secondary" loading={act.isPending}>{t("portal.sales.customers.block")}</Button>
      </div>
    </form>
  );
}

// ── Products ─────────────────────────────────────────────────────────────────────────────────────────────────────

/** What the company sells (US-P3-SAL-02 AC1): each a material fraction with its sale unit. */
export function ProductsPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [includeArchived, setIncludeArchived] = useState(false);
  const products = useProducts(includeArchived);
  const materials = useMaterials(true);
  const materialName = (id: string) => materials.data?.find((m) => m.id === id)?.code ?? "—";

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.sales.products.title")}
        actions={can(ProductsManagePermission) && (
          <Button asChild>
            <Link to="/settings/products/new">{t("portal.sales.products.new")}</Link>
          </Button>
        )}
      />
      <Checkbox label={t("portal.sales.includeArchived")} checked={includeArchived} onChange={(e) => { setIncludeArchived(e.target.checked); }} className="self-start" />
      <DataTable<Product>
        caption={t("portal.sales.products.title")}
        rows={products.data ?? []}
        rowKey={(product) => product.id}
        loading={products.isPending && products.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.sales.products.none")} />}
        columns={[
          { key: "code", header: t("portal.sales.code"), cell: (product) => <span translate="no">{product.code}</span> },
          {
            key: "name",
            header: t("portal.sales.name"),
            cell: (product) => <Link to="/settings/products/$productId" params={{ productId: product.id }} className={link} translate="no">{product.name}</Link>,
          },
          { key: "material", header: t("portal.sales.products.material"), cell: (product) => <span translate="no">{materialName(product.materialId)}</span> },
          { key: "unit", header: t("portal.sales.products.saleUnit"), cell: (product) => t(`portal.sales.unit.${product.saleUnit}`) },
          {
            key: "status",
            header: t("portal.sales.status"),
            cell: (product) => product.status === "active"
              ? <StatusChip status="ok">{t("portal.sales.status.active")}</StatusChip>
              : <StatusChip status="pending">{t("portal.sales.status.archived")}</StatusChip>,
          },
        ]}
      />
    </div>
  );
}

/** One product, or a new one. */
export function ProductPage({ productId }: { productId?: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const product = useQuery({
    queryKey: productKey(productId ?? "new"),
    queryFn: async () => (await api.GET("/api/v1/sales/products/{productId}", { params: { path: { productId: productId ?? "" } } })).data ?? null,
    enabled: productId !== undefined,
  });

  if (productId !== undefined && product.isPending) {
    return <PageSkeleton />;
  }

  if (productId !== undefined && !product.data) {
    return <EmptyState icon={SearchX} title={t("portal.notFound")} />;
  }

  return <ProductForm key={product.data?.id ?? "new"} product={product.data ?? null} />;
}

/** Creating, updating and re-reading a product. */
function productCalls(api: Api, product: Product | null, body: () => ProductInput) {
  return recordCalls(product, {
    create: async () => (await api.POST("/api/v1/sales/products", { body: body() })).data,
    update: async ({ id }, header) => (await api.PUT("/api/v1/sales/products/{productId}", { params: { path: { productId: id }, header }, body: body() })).data,
    read: async ({ id }) => (await api.GET("/api/v1/sales/products/{productId}", { params: { path: { productId: id } } })).data,
  });
}

/** Where a saved product is cached, and its page. */
const productPlace: RecordPlace = {
  listKey: productsKey, recordKey: productKey, open: (navigate, id) => navigate({ to: "/settings/products/$productId", params: { productId: id } }),
};

const productDraft = (record: Product | null) => ({ name: record?.name ?? "", materialId: record?.materialId ?? "", saleUnit: record?.saleUnit ?? "t" });

type ProductDraft = ReturnType<typeof productDraft>;

const productBody = (product: Product | null, code: string, draft: ProductDraft): ProductInput =>
  ({ code: product ? null : code, name: draft.name, materialId: draft.materialId || null, saleUnit: draft.saleUnit });

function ProductForm({ product }: { product: Product | null }) {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const manages = can(ProductsManagePermission);
  const editable = manages && product?.status !== "archived";
  const [code, setCode] = useState(product?.code ?? "");
  const { draft, setDraft, version, accept } = useRecordDraft(product, productDraft);
  const cache = useRecordCache<Product>(productPlace);
  const calls = productCalls(api, product, () => productBody(product, code, draft));
  const saving = useVersionedSave({ record: product, version, accept, ...calls, ...cache });

  return (
    <div className="flex max-w-4xl flex-col gap-6">
      <ProductHeader product={product} manages={manages} />

      <VersionedForm saving={saving} editable={editable} label={product ? t("portal.sales.save") : t("portal.sales.products.create")}>
        <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-2">
          <CodeField isNew={product === null} hint={t("portal.sales.products.codeHint")} code={code} setCode={setCode} editable={editable} />
          <ProductFields product={product} draft={draft} setDraft={setDraft} editable={editable} />
        </fieldset>
      </VersionedForm>

      {product && manages && <ProductArchiving product={product} refresh={cache.refresh} />}
    </div>
  );
}

function ProductHeader({ product, manages }: { product: Product | null; manages: boolean }) {
  const { t } = useTranslation();
  return (
    <PageHeader
      breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }, { to: "/settings/products", label: t("portal.sales.products.title") }]} />}
      title={product ? product.name : t("portal.sales.products.new")}
      titleTranslate={product ? "no" : undefined}
    >
      {product?.status === "archived" && <p className="text-text-muted">{t("portal.sales.products.archivedHint")}</p>}
      {!manages && <p className="text-text-muted">{t("portal.sales.readOnly")}</p>}
    </PageHeader>
  );
}

interface ProductFieldsProps {
  product: Product | null;
  draft: ProductDraft;
  setDraft: (update: (current: ProductDraft) => ProductDraft) => void;
  editable: boolean;
}

function ProductFields({ product, draft, setDraft, editable }: ProductFieldsProps) {
  const { t } = useTranslation();
  const materials = useMaterials();
  // Only fractions that are sold (raw rock is not a product); the product's own material stays listed even if archived since.
  const fractions = (materials.data ?? []).filter((m) => m.kind === "product" || m.id === product?.materialId);
  const set = (key: keyof ProductDraft) => (value: string) => { setDraft((d) => ({ ...d, [key]: value })); };
  return (
    <>
      <TextField label={t("portal.sales.name")} value={draft.name} required onChange={onText(set("name"))} />
      <SelectField
        label={t("portal.sales.products.material")}
        description={t("portal.sales.products.materialHint")}
        value={draft.materialId}
        onValueChange={set("materialId")}
        options={fractions.map((m) => ({ value: m.id, label: `${m.code} — ${m.name}` }))}
        disabled={!editable}
      />
      <SelectField
        label={t("portal.sales.products.saleUnit")}
        value={draft.saleUnit}
        onValueChange={set("saleUnit")}
        options={saleUnits.map((value) => ({ value, label: t(`portal.sales.unit.${value}`) }))}
        disabled={!editable}
      />
    </>
  );
}

/** Archives an active product, or restores an archived one. */
function ProductArchiving({ product, refresh }: { product: Product; refresh: (saved: Product) => Promise<void> }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const toast = useToast();
  const archive = useMutation({
    mutationFn: async (action: "archive" | "restore") => withStepUp(async () => action === "archive"
      ? (await api.POST("/api/v1/sales/products/{productId}/archive", { params: { path: { productId: product.id } } })).data
      : (await api.POST("/api/v1/sales/products/{productId}/restore", { params: { path: { productId: product.id } } })).data),
    onSuccess: async (saved, action) => {
      if (saved) {
        await refresh(saved);
        toast({ status: "ok", title: t(action === "archive" ? "portal.sales.archived" : "portal.sales.restored") });
      }
    },
  });

  return (
    <div>
      {product.status === "active"
        ? <Button variant="secondary" loading={archive.isPending} onClick={() => { archive.mutate("archive"); }}>{t("portal.sales.archive")}</Button>
        : <Button loading={archive.isPending} onClick={() => { archive.mutate("restore"); }}>{t("portal.sales.restore")}</Button>}
    </div>
  );
}

// ── Price lists ──────────────────────────────────────────────────────────────────────────────────────────────────

/**
 * Price list versions per site (US-P3-SAL-02 AC2, ADR-0042): the site's prices and customers' own, each from a date on the
 * company's clock until the next version. A version in force never changes; a new version corrects it. Unit prices are
 * hidden from roles that may not read them.
 */
export function PriceListsPage() {
  const { t } = useTranslation();
  const sites = useSites();
  const [siteId, setSiteId] = useState("");
  // Until the person picks one, the first site.
  const site = siteId !== "" ? siteId : (sites.data?.[0]?.id ?? "");

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.sales.prices.title")}
        description={t("portal.sales.prices.description")}
      />
      {(sites.data ?? []).length === 0
        ? <EmptyState title={t("portal.sales.prices.noSites")} />
        : (
          <>
            <div className="max-w-sm">
              <SelectField
                label={t("portal.sales.prices.site")}
                value={site}
                onValueChange={setSiteId}
                options={(sites.data ?? []).map((s) => ({ value: s.id, label: s.name }))}
              />
            </div>
            <Versions key={`versions-${site}`} siteId={site} />
            <NewVersion key={`new-${site}`} siteId={site} />
            <PricePreview key={`preview-${site}`} siteId={site} />
          </>
        )}
    </div>
  );
}

/** A product's code, or a dash for one no longer listed. */
const codeOf = (products: Product[] | undefined, id: string) => products?.find((p) => p.id === id)?.code ?? "—";

/** A customer's name; `null` is every customer of the site. */
function useCustomerName() {
  const { t } = useTranslation();
  const customers = useCustomers();
  return (id: string | null) => (id === null ? t("portal.sales.prices.everyCustomer") : customers.data?.find((c) => c.id === id)?.legalName ?? "—");
}

function useWithdrawPriceList() {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const changed = usePriceListsChanged();
  return useMutation({
    mutationFn: async (id: string) => withStepUp(async () => (await api.POST("/api/v1/sales/price-lists/{priceListId}/withdraw", { params: { path: { priceListId: id } } })).data),
    onSuccess: () => changed(t("portal.sales.prices.withdrawn")),
  });
}

function PriceLines({ list, products }: { list: PriceList; products: Product[] | undefined }) {
  return (
    <ul className="flex flex-col gap-1">
      {list.lines.map((line) => (
        <li key={line.productId}>
          <span translate="no">{codeOf(products, line.productId)}</span>
          {" "}
          <Price amount={line.unitPrice} currency={list.currency} />
        </li>
      ))}
    </ul>
  );
}

function Versions({ siteId }: { siteId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const { date } = useFormats();
  const lists = usePriceLists(siteId);
  const products = useProducts(true);
  const customerName = useCustomerName();
  const withdraw = useWithdrawPriceList();
  // Only a version not yet in force can be withdrawn; one in force is corrected by a new version.
  const withdrawable = (list: PriceList) => can(PricesManagePermission) && list.status === "active" && !list.inForce;

  return (
    <DataTable<PriceList>
      caption={t("portal.sales.prices.versions")}
      rows={lists.data ?? []}
      rowKey={(list) => list.id}
      loading={lists.isPending && lists.fetchStatus !== "idle"}
      empty={<EmptyState title={t("portal.sales.prices.none")} />}
      columns={[
        { key: "from", header: t("portal.sales.prices.effectiveFrom"), cell: (list) => date(list.effectiveFrom) },
        { key: "customer", header: t("portal.sales.prices.customer"), cell: (list) => <span translate="no">{customerName(list.customerId)}</span> },
        { key: "lines", header: t("portal.sales.prices.lines"), cell: (list) => <PriceLines list={list} products={products.data} /> },
        { key: "state", header: t("portal.sales.status"), cell: (list) => <PriceListState list={list} /> },
        {
          key: "actions",
          header: t("portal.sales.actions"),
          cell: (list) => withdrawable(list)
            ? <Button variant="secondary" loading={withdraw.isPending} onClick={() => { withdraw.mutate(list.id); }}>{t("portal.sales.prices.withdraw")}</Button>
            : null,
        },
      ]}
    />
  );
}

function PriceListState({ list }: { list: PriceList }) {
  const { t } = useTranslation();
  if (list.status === "withdrawn") {
    return <StatusChip status="warning">{t("portal.sales.prices.state.withdrawn")}</StatusChip>;
  }

  return list.inForce
    ? <StatusChip status="ok">{t("portal.sales.prices.state.inForce")}</StatusChip>
    : <StatusChip status="pending">{t("portal.sales.prices.state.scheduled")}</StatusChip>;
}

/** A price typed but not readable as one. */
const isBadPrice = (text: string) => text.trim() !== "" && priceText(text) === null;

/** Every customer (the empty choice, shown as `everyone`) or one of them. */
function CustomerChoice({ value, onChange, everyone }: { value: string; onChange: (customerId: string) => void; everyone: string }) {
  const { t } = useTranslation();
  const customers = useCustomers();
  const options = [{ value: "all", label: everyone }, ...(customers.data ?? []).map((c) => ({ value: c.id, label: `${c.code} — ${c.legalName}` }))];
  return (
    <SelectField
      label={t("portal.sales.prices.customer")}
      value={value || "all"}
      onValueChange={(choice) => { onChange(choice === "all" ? "" : choice); }}
      options={options}
    />
  );
}

/** The prices typed (an empty price leaves the product out of the version). */
const filledPrices = (prices: Record<string, string>) => Object.entries(prices).filter(([, text]) => text.trim() !== "");

/** At least one price, and every price readable. */
const readyToCreate = (filled: [string, string][]) => filled.length > 0 && !filled.some(([, text]) => isBadPrice(text));

function useCreatePriceList(onCreated: () => void) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const changed = usePriceListsChanged();
  return useMutation({
    mutationFn: async (body: PriceListInput) => withStepUp(async () => (await api.POST("/api/v1/sales/price-lists", { body })).data),
    onSuccess: async (created) => {
      if (created) {
        onCreated();
        await changed(t("portal.sales.prices.created"));
      }
    },
  });
}

interface ProductPricesProps {
  currency: string;
  prices: Record<string, string>;
  setPrices: (update: (current: Record<string, string>) => Record<string, string>) => void;
  checked: boolean;
}

/** A price per product, in the version's currency and the product's sale unit. */
function ProductPrices({ currency, prices, setPrices, checked }: ProductPricesProps) {
  const { t } = useTranslation();
  const products = useProducts();
  const priceOf = (id: string) => prices[id] ?? "";
  const setPrice = (id: string) => onText((text) => { setPrices((current) => ({ ...current, [id]: text })); });
  return (
    <div className="grid gap-4 md:grid-cols-3">
      {(products.data ?? []).map((product) => (
        <TextField
          key={product.id}
          label={`${product.code} (${currency}/${t(`portal.sales.unitShort.${product.saleUnit}`)})`}
          inputMode="decimal"
          value={priceOf(product.id)}
          error={checked && isBadPrice(priceOf(product.id)) ? t("portal.sales.prices.priceInvalid") : undefined}
          onChange={setPrice(product.id)}
        />
      ))}
    </div>
  );
}

/** A new version: from today or later, a price per product (an empty price leaves the product out of this list). */
function NewVersion({ siteId }: { siteId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const { tenant } = useCurrentTenant();
  const today = todayIn(tenant?.timeZone ?? "UTC");
  const [customerId, setCustomerId] = useState("");
  const [currency, setCurrency] = useState(tenant?.currency ?? "EUR");
  const [effectiveFrom, setEffectiveFrom] = useState(today);
  const [prices, setPrices] = useState<Record<string, string>>({});
  const [checked, setChecked] = useState(false);
  const filled = filledPrices(prices);
  const create = useCreatePriceList(() => {
    setPrices({});
    setChecked(false);
  });

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    setChecked(true);
    if (readyToCreate(filled)) {
      create.mutate({ siteId, customerId: customerId || null, currency, effectiveFrom, lines: filled.map(([productId, text]) => ({ productId, unitPrice: priceText(text) })) });
    }
  };

  if (!can(PricesManagePermission)) {
    return null;
  }

  return (
    <form className={card} noValidate onSubmit={submit}>
      <h2 className="text-lg font-semibold">{t("portal.sales.prices.new")}</h2>
      <p className="text-text-muted">{t("portal.sales.prices.newHint")}</p>
      <div className="grid gap-4 md:grid-cols-3">
        <CustomerChoice value={customerId} onChange={setCustomerId} everyone={t("portal.sales.prices.everyCustomer")} />
        <TextField label={t("portal.sales.prices.currency")} value={currency} maxLength={3} onChange={onCode(setCurrency)} />
        <TextField
          label={t("portal.sales.prices.effectiveFrom")}
          description={t("portal.sales.prices.effectiveFromHint")}
          type="date"
          min={today}
          value={effectiveFrom}
          onChange={onText(setEffectiveFrom)}
        />
      </div>
      <ProductPrices currency={currency} prices={prices} setPrices={setPrices} checked={checked} />
      {checked && filled.length === 0 && <p role="alert" className="font-semibold text-danger">{t("portal.sales.prices.linesRequired")}</p>}
      <div>
        <Button type="submit" loading={create.isPending}>{t("portal.sales.prices.create")}</Button>
      </div>
    </form>
  );
}

interface PriceQuestion {
  siteId: string;
  productId: string;
  customerId: string;
  day: string;
}

/** The price on a day; null when no list prices it (an answer, not a failure: the desk shows the same). */
async function askPrice(api: Api, { siteId, productId, customerId, day }: PriceQuestion) {
  // Midday UTC of the chosen day: its date on the company's clock is that day for every time zone within ±12 h.
  try {
    const response = await api.GET("/api/v1/sales/prices", {
      params: { query: { siteId, productId, ...(customerId ? { customerId } : {}), at: `${day}T12:00:00Z` } },
    });
    return response.data ?? null;
  } catch (error) {
    if (error instanceof ApiError && error.code === "sales.no_price") {
      return null;
    }

    throw error;
  }
}

/** "Price on date": the answer the weighbridge will get (customer's version, else the site's, else none). */
function PricePreview({ siteId }: { siteId: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const { tenant } = useCurrentTenant();
  const { date } = useFormats();
  const products = useProducts();
  const [productId, setProductId] = useState("");
  const [customerId, setCustomerId] = useState("");
  const [day, setDay] = useState(todayIn(tenant?.timeZone ?? "UTC"));
  const [quote, setQuote] = useState<PriceQuote | null | undefined>(undefined);

  const ask = useMutation({
    mutationFn: async () => askPrice(api, { siteId, productId, customerId, day }),
    onSuccess: (answer) => { setQuote(answer); },
  });

  return (
    <form className={card} noValidate onSubmit={(event) => { event.preventDefault(); if (productId) { ask.mutate(); } }}>
      <h2 className="text-lg font-semibold">{t("portal.sales.prices.preview")}</h2>
      <div className="grid gap-4 md:grid-cols-3">
        <SelectField
          label={t("portal.sales.prices.product")}
          value={productId}
          onValueChange={(value) => { setProductId(value); setQuote(undefined); }}
          options={(products.data ?? []).map((p) => ({ value: p.id, label: `${p.code} — ${p.name}` }))}
        />
        <CustomerChoice
          value={customerId}
          onChange={(id) => { setCustomerId(id); setQuote(undefined); }}
          everyone={t("portal.sales.prices.anyCustomer")}
        />
        <TextField label={t("portal.sales.prices.date")} type="date" value={day} onChange={(e) => { setDay(e.target.value); setQuote(undefined); }} />
      </div>
      <div>
        <Button type="submit" variant="secondary" loading={ask.isPending} disabled={!productId}>{t("portal.sales.prices.ask")}</Button>
      </div>
      {quote === null && <p role="status" className="font-semibold">{t("portal.sales.prices.noPrice")}</p>}
      {quote && (
        <p role="status" className="font-semibold">
          <Price amount={quote.unitPrice} currency={quote.currency} />
          {" / "}
          {t(`portal.sales.unitShort.${quote.saleUnit}`)}
          {" — "}
          {t(`portal.sales.prices.source.${quote.source}`, { date: date(quote.effectiveFrom) })}
        </p>
      )}
    </form>
  );
}
