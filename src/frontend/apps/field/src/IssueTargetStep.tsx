import { useCallback, useEffect, useState } from "react";
import { ClipboardList, Tractor } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { words, type WorkOrderRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import type { IssueTarget } from "./issueRecord";
import { MachineFinder } from "./MachineFinder";
import { findMachine } from "./machines";
import type { FormEnvironment } from "./StartShift";

/** The site's work orders that take parts, by number; null until they are read. */
function useOrders(environment: FormEnvironment): WorkOrderRow[] | null {
  const [orders, setOrders] = useState<WorkOrderRow[] | null>(null);
  useEffect(() => { void environment.db.workOrders.toArray().then((rows) => { setOrders(rows.sort((a, b) => a.number.localeCompare(b.number))); }); }, [environment.db]);
  return orders;
}

function matches(order: WorkOrderRow, text: string): boolean {
  const own = words(`${order.number} ${order.assetCode} ${order.description}`);
  return words(text).every((word) => own.some((one) => one.startsWith(word)));
}

function Orders({ environment, onChoose }: { environment: FormEnvironment; onChoose: (target: IssueTarget) => void }) {
  const { t } = useTranslation();
  const orders = useOrders(environment);
  const [text, setText] = useState("");
  const found = (orders ?? []).filter((order) => matches(order, text));
  return (
    <>
      <TextField label={t("field.store.order.search")} value={text} autoComplete="off" onChange={(e) => { setText(e.target.value); }} />
      {orders !== null && found.length === 0 && <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.store.order.none")}</p>}
      {found.map((order) => (
        <Button key={order.id} block variant="secondary" onClick={() => { onChoose({ kind: "order", id: order.id, label: `${order.number} · ${order.assetCode}` }); }} className="min-h-20 justify-start text-start text-xl">
          <ClipboardList aria-hidden className="size-8" />
          <span className="flex flex-col items-start">
            <span><span className="font-mono font-bold">{order.number}</span> · {order.assetCode}</span>
            <span className="text-base font-medium">{order.description}</span>
          </span>
        </Button>
      ))}
    </>
  );
}

/** What the parts are for (US-P5-INV-05 AC1): a work order of the site first, else a machine directly. */
export function IssueTargetStep({ environment, onChoose, onMachine }: { environment: FormEnvironment; onChoose: (target: IssueTarget) => void; onMachine: () => void }) {
  const { t } = useTranslation();
  return (
    <>
      <h2 className="text-2xl font-semibold">{t("field.store.order.title")}</h2>
      <Orders environment={environment} onChoose={onChoose} />
      <Button block variant="secondary" onClick={onMachine} className="min-h-16 text-xl">
        <Tractor aria-hidden className="size-8" />
        {t("field.store.machine.open")}
      </Button>
    </>
  );
}

/** The machine the parts are for, when there is no work order; a page of its own. */
export function TargetMachine({ environment, onChoose, onBack }: { environment: FormEnvironment; onChoose: (target: IssueTarget) => void; onBack: () => void }) {
  const { t } = useTranslation();
  const { session, db } = environment;
  const find = useCallback((text: string) => findMachine(db, text), [db]);
  return (
    <MachineFinder find={find} scanner={environment.scanner} onBack={onBack} title={t("field.store.machine.title")}
      who={t("field.unlock.user", { name: session.name, employeeId: session.employeeId })} onChoose={(machine) => { onChoose({ kind: "machine", id: machine.id, label: `${machine.code} ${machine.name}` }); }} />
  );
}
