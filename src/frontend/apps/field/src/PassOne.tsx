import { Suspense, useEffect, useState } from "react";
import { Camera as CameraIcon, CircleCheck, RotateCcw, Scale } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { CustomerRow, KarryOfflineDb, OrderRow, ProductRow, TicketCorrection, TruckRow } from "@karry/offline";
import { Button, SelectField, TextField } from "@karry/ui";
import type { Camera, Photo } from "./camera";
import { PhotoCapture } from "./lazyParts";
import { PartBoundary } from "./PartBoundary";
import { changePassOne, keepPassOne, passOneProblems, type Direction, type PassOneInput } from "./passOneRules";

/** What the first pass needs from the desk. */
/** A weighing that corrects a reversed ticket (P3.6 slice 5): what it replaces, and the original's number as shown. */
export interface Correcting { corrects: TicketCorrection; number: string }

export interface PassOneEnvironment {
  db: KarryOfflineDb;
  camera: Camera | null;
  take: (video: HTMLVideoElement) => Promise<Photo>;
  /** The unlocked weighmaster. */
  userId: string;
  /** The app's version, as a signed ticket's envelope names it. */
  appVersion: string;
  /** Who is unlocked, as a printed ticket names the weighmaster: name and employee ID. */
  weighmaster: string;
}

const noCustomer = "none";
const noOrder = "none";

interface Parties { customers: CustomerRow[]; products: ProductRow[]; orders: OrderRow[] }

/** The customers who may load here, the active products and the site's open orders, as the desk downloaded them. */
function useParties(db: KarryOfflineDb) {
  const [parties, setParties] = useState<Parties>({ customers: [], products: [], orders: [] });
  useEffect(() => {
    void Promise.all([db.customers.orderBy("code").toArray(), db.products.orderBy("code").toArray(), db.orders.toArray()])
      .then(([customers, products, orders]) => { setParties({ customers, products, orders }); });
  }, [db]);
  return parties;
}

/** The indicator photo: taken with the app's camera (RULE-WB-05), retaken until kept. */
export function IndicatorPhoto({ environment, photo, onPhoto }: { environment: PassOneEnvironment; photo: Photo | null; onPhoto: (photo: Photo) => void }) {
  const { t } = useTranslation();
  const [capturing, setCapturing] = useState(false);
  if (capturing) {
    return (
      <PartBoundary fallback={<p role="alert" className="font-medium text-danger">{t("field.start.partMissing")}</p>}>
        <Suspense fallback={<p>{t("field.start.loading")}</p>}>
          <PhotoCapture camera={environment.camera} take={environment.take} label={t("field.desk.indicatorPhoto")}
            onPhoto={(taken) => { onPhoto(taken); setCapturing(false); }} onCancel={() => { setCapturing(false); }} />
        </Suspense>
      </PartBoundary>
    );
  }

  return (
    <div className="flex flex-col gap-2">
      <Button variant={photo ? "secondary" : "primary"} onClick={() => { setCapturing(true); }} className="min-h-14 text-lg">
        {photo ? <RotateCcw aria-hidden className="size-6" /> : <CameraIcon aria-hidden className="size-6" />}
        {t(photo ? "field.desk.retakePhoto" : "field.desk.takePhoto")}
      </Button>
      {photo && <p className="flex items-center gap-2 font-medium text-success"><CircleCheck aria-hidden className="size-5" />{t("field.desk.photoTaken")}</p>}
    </div>
  );
}

/**
 * The first pass (US-P3-WB-01): direction, customer (optional: a walk-in sale) and product, the indicator's weight
 * typed with the weight field focused, the indicator photo. Kept on the desk; the truck is then open.
 */
/** Keeping the pass: the problems shown once the weighmaster tried, and whether the truck was open already. */
function useKeep(environment: PassOneEnvironment, truck: TruckRow, input: PassOneInput, kept: { elapsed: () => number; onKept: () => void }) {
  const [tried, setTried] = useState(false);
  const [refused, setRefused] = useState(false);
  const problems = passOneProblems(input);
  const keep = async () => {
    setTried(true);
    if (problems.length > 0) {
      return;
    }

    const open = await keepPassOne(environment.db, truck, input, { userId: environment.userId, at: new Date(), firstPassMs: kept.elapsed() });
    if (open) {
      kept.onKept();
    } else {
      setRefused(true);
    }
  };
  return { keep, refused, shown: tried ? problems : [] };
}

/** The chosen customer's open orders (P3.6 slice 8): choosing one takes its product; none for a walk-in sale. */
function OrderField({ parties, input, change }: { parties: Parties; input: PassOneInput; change: (values: Partial<PassOneInput>) => void }) {
  const { t } = useTranslation();
  const orders = parties.orders.filter((o) => o.customerId === input.customerId);
  if (orders.length === 0) {
    return null;
  }

  const product = (id: string) => parties.products.find((p) => p.id === id)?.code ?? "";
  return (
    <SelectField label={t("field.desk.order")} value={input.orderId ?? noOrder}
      options={[{ value: noOrder, label: t("field.desk.noOrder") }, ...orders.map((o) => ({
        value: o.id, label: `${o.reference ?? "—"} · ${product(o.productId)} · ${String(Number(o.quantity))} ${t(`field.desk.unit.${o.unit}`)}`,
      }))]}
      onValueChange={(value) => { change({ orderId: value === noOrder ? null : value }); }} />
  );
}

/** The customer (optional; a blocked one is marked), their order (optional) and the product of the pass. */
function Parties({ db, input, shown, change }: {
  db: KarryOfflineDb; input: PassOneInput; shown: string[]; change: (values: Partial<PassOneInput>) => void;
}) {
  const { t } = useTranslation();
  const parties = useParties(db);
  const { customers, products } = parties;
  const changeParties = (values: Partial<PassOneInput>) => { change(changePassOne(input, values, parties.orders)); };
  return (
    <>
      <SelectField label={t("field.desk.customer")} value={input.customerId ?? noCustomer}
        options={[{ value: noCustomer, label: t("field.desk.noCustomer") }, ...customers.map((c) => ({
          value: c.id, label: `${c.code} · ${c.legalName}${c.blocked ? ` · ${t("field.desk.blocked")}` : ""}`,
        }))]}
        onValueChange={(value) => { changeParties({ customerId: value === noCustomer ? null : value }); }} />
      <OrderField parties={parties} input={input} change={changeParties} />
      <SelectField label={t("field.desk.product")} value={input.productId ?? undefined} placeholder={t("field.desk.pickProduct")}
        error={shown.includes("product") ? t("field.desk.productRequired") : undefined}
        options={products.map((p) => ({ value: p.id, label: `${p.code} · ${p.name}` }))}
        onValueChange={(value) => { changeParties({ productId: value }); }} />
    </>
  );
}

export function PassOne({ environment, truck, correcting, elapsed, onKept, onCancel }: {
  environment: PassOneEnvironment;
  truck: TruckRow;
  /** The reversed ticket this weighing corrects, if any. */
  correcting?: Correcting | null;
  /** The weighmaster's time on this truck so far, in ms, kept with the pass (P3.5 slice 10, TC-P3-WB-020). */
  elapsed: () => number;
  onKept: () => void;
  onCancel: () => void;
}) {
  const { t } = useTranslation();
  const [input, setInput] = useState<PassOneInput>({
    direction: "outbound", customerId: null, productId: null, weight: "", photo: null, driver: "", ...(correcting ? { corrects: correcting.corrects } : {}),
  });
  const change = (values: Partial<PassOneInput>) => { setInput((current) => ({ ...current, ...values })); };
  const { keep, refused, shown } = useKeep(environment, truck, input, { elapsed, onKept });

  return (
    <section aria-label={t("field.desk.passOne")} className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-primary bg-surface p-4">
      <h2 className="text-2xl font-semibold">{t("field.desk.passOneOf", { plate: truck.plate })}</h2>
      {correcting && <p className="rounded-lg bg-surface-muted p-3 font-medium">{t("field.desk.correcting", { number: correcting.number })}</p>}
      <SelectField label={t("field.desk.direction")} value={input.direction}
        options={(["outbound", "inbound"] as const).map((d) => ({ value: d, label: t(`field.desk.direction.${d}`) }))}
        onValueChange={(value) => { change({ direction: value as Direction }); }} />
      <TextField autoFocus label={t("field.desk.weight")} description={t("field.desk.weightHint")} inputMode="numeric" autoComplete="off"
        value={input.weight} error={shown.includes("weight") ? t("field.desk.weightInvalid") : undefined} className="text-2xl"
        onChange={(e) => { change({ weight: e.target.value }); }}
        onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void keep(); } }} />
      <Parties db={environment.db} input={input} shown={shown} change={change} />
      <TextField label={t("field.desk.driver")} autoComplete="off" value={input.driver} onChange={(e) => { change({ driver: e.target.value }); }} />
      <IndicatorPhoto environment={environment} photo={input.photo} onPhoto={(photo) => { change({ photo }); }} />
      {shown.includes("photo") && <p role="alert" className="font-medium text-danger">{t("field.desk.photoRequired")}</p>}
      {refused && <p role="alert" className="font-medium text-danger">{t("field.desk.alreadyOpen")}</p>}
      <div className="flex flex-wrap gap-3">
        <Button onClick={() => { void keep(); }} className="min-h-14 text-lg">
          <Scale aria-hidden className="size-6" />
          {t("field.desk.keepPassOne")}
        </Button>
        <Button variant="secondary" onClick={onCancel} className="min-h-14">{t("field.desk.cancel")}</Button>
      </div>
    </section>
  );
}
