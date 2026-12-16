import { useEffect, useState } from "react";
import { ClipboardList, Siren } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { WorkOrderRow } from "@karry/offline";
import { Button } from "@karry/ui";
import { BreakdownReport } from "./BreakdownReport";
import { FuelHeader } from "./FuelParts";
import type { FormEnvironment } from "./StartShift";
import { WorkOrderReport } from "./WorkOrderReport";

/** What the hub has signed, for the home's notice. */
export type MaintenanceSaved = "breakdown" | "workReport";

type Screen = { name: "hub" } | { name: "breakdown" } | { name: "report"; order: WorkOrderRow };

/** The site's scheduled and in-progress work orders as the tablet keeps them: those planned for this person first, then by number. */
function useWorkOrders(environment: FormEnvironment): WorkOrderRow[] | null {
  const [orders, setOrders] = useState<WorkOrderRow[] | null>(null);
  const me = environment.session.userId;
  useEffect(() => {
    void environment.db.workOrders.toArray().then((rows) => {
      const mine = (order: WorkOrderRow) => Number(!order.plannedFor.includes(me));
      setOrders(rows.sort((a, b) => mine(a) - mine(b) || a.number.localeCompare(b.number)));
    });
  }, [environment.db, me]);
  return orders;
}

function OrderButton({ order, mine, onChoose }: { order: WorkOrderRow; mine: boolean; onChoose: () => void }) {
  const { t } = useTranslation();
  return (
    <Button block variant="secondary" onClick={onChoose} className="min-h-20 justify-start text-xl">
      <ClipboardList aria-hidden className="size-8" />
      <span className="flex flex-col items-start">
        <span><span className="font-mono font-bold">{order.number}</span> · {order.assetCode}{mine && ` · ${t("field.maintenance.orders.mine")}`}</span>
        <span className="text-base font-medium">{order.description}</span>
      </span>
    </Button>
  );
}

/**
 * Maintenance on the tablet (US-P4-MNT-08 AC3, US-P4-MNT-09): report a breakdown, and see the site's scheduled work to
 * report on it, with no network. What is signed waits in the outbox until the tablet syncs.
 */
export function MaintenanceHub({ environment, onDone, onBack }: { environment: FormEnvironment; onDone: (saved: MaintenanceSaved) => void; onBack: () => void }) {
  const { t } = useTranslation();
  const [screen, setScreen] = useState<Screen>({ name: "hub" });
  const orders = useWorkOrders(environment);
  const hub = () => { setScreen({ name: "hub" }); };
  if (screen.name === "breakdown") {
    return <BreakdownReport environment={environment} onDone={() => { onDone("breakdown"); }} onCancel={hub} />;
  }

  if (screen.name === "report") {
    return <WorkOrderReport environment={environment} order={screen.order} onDone={() => { onDone("workReport"); }} onCancel={hub} />;
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.maintenance.title")} session={environment.session} back={{ label: t("field.maintenance.back"), onBack }} />
      <Button block onClick={() => { setScreen({ name: "breakdown" }); }} className="min-h-20 text-xl">
        <Siren aria-hidden className="size-8" />
        {t("field.maintenance.breakdown.title")}
      </Button>
      <h2 className="text-2xl font-bold">{t("field.maintenance.orders.title")}</h2>
      {orders?.length === 0 && <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.maintenance.orders.none")}</p>}
      {orders?.map((order) => (
        <OrderButton key={order.id} order={order} mine={order.plannedFor.includes(environment.session.userId)} onChoose={() => { setScreen({ name: "report", order }); }} />
      ))}
    </div>
  );
}
