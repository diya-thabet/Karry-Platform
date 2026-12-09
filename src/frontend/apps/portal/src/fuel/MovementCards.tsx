import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Card, DataTable, EmptyState } from "@karry/ui";
import { useDeliveries, useDips, useDispenses, type Delivery, type Dip, type Dispense, type Storage } from "./api";
import { Flags } from "./Flags";
import { useFuelFormat } from "./format";

/** One list of what the tablets signed on a storage: a heading, a table, a line when there is nothing yet. */
function MovementCard({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{title}</h2>
        {children}
      </div>
    </Card>
  );
}

/** The storage's dip readings, with the litres the table in force read from each. */
export function DipsCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const dips = useDips(storage.id);
  const format = useFuelFormat();
  return (
    <MovementCard title={t("portal.fuel.dips")}>
      <DataTable<Dip>
        caption={t("portal.fuel.dips")} rows={dips.data ?? []} rowKey={(d) => d.id} loading={dips.isPending} empty={<EmptyState title={t("portal.fuel.noDips")} />}
        columns={[
          { key: "at", header: t("portal.fuel.at"), cell: (d) => format.time(d.at) },
          { key: "dip", header: t("portal.fuel.dip"), cell: (d) => format.number(d.dipCm) },
          { key: "litres", header: t("portal.fuel.litres"), cell: (d) => (d.litres == null ? "—" : format.number(d.litres)) },
          { key: "flags", header: t("portal.fuel.flags"), cell: (d) => <Flags flags={d.flags} /> },
        ]}
      />
    </MovementCard>
  );
}

/** The storage's deliveries: the note's litres beside the litres the two dips say went in. */
export function DeliveriesCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const deliveries = useDeliveries(storage.id);
  const format = useFuelFormat();
  return (
    <MovementCard title={t("portal.fuel.deliveries")}>
      <DataTable<Delivery>
        caption={t("portal.fuel.deliveries")} rows={deliveries.data ?? []} rowKey={(d) => d.id} loading={deliveries.isPending} empty={<EmptyState title={t("portal.fuel.noDeliveries")} />}
        columns={[
          { key: "at", header: t("portal.fuel.at"), cell: (d) => format.time(d.at) },
          { key: "supplier", header: t("portal.fuel.supplier"), cell: (d) => `${d.supplier} · ${d.noteNumber}` },
          { key: "note", header: t("portal.fuel.noteLitres"), cell: (d) => format.number(d.deliveredLitres) },
          { key: "measured", header: t("portal.fuel.measuredLitres"), cell: (d) => (d.measuredLitres == null ? "—" : format.number(d.measuredLitres)) },
          { key: "flags", header: t("portal.fuel.flags"), cell: (d) => <Flags flags={d.flags} /> },
        ]}
      />
    </MovementCard>
  );
}

/** The storage's refuels, each linked to its machine. */
export function DispensesCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const dispenses = useDispenses(storage.id);
  const format = useFuelFormat();
  return (
    <MovementCard title={t("portal.fuel.dispenses")}>
      <DataTable<Dispense>
        caption={t("portal.fuel.dispenses")} rows={dispenses.data ?? []} rowKey={(d) => d.id} loading={dispenses.isPending} empty={<EmptyState title={t("portal.fuel.noDispenses")} />}
        columns={[
          { key: "at", header: t("portal.fuel.at"), cell: (d) => format.time(d.at) },
          { key: "machine", header: t("portal.fuel.machine"), cell: (d) => <Link to="/assets/$assetId" params={{ assetId: d.assetId }} className="text-primary underline-offset-4 hover:underline">{t("portal.fuel.openMachine")}</Link> },
          { key: "litres", header: t("portal.fuel.litres"), cell: (d) => format.number(d.litres) },
          { key: "flags", header: t("portal.fuel.flags"), cell: (d) => <Flags flags={d.flags} /> },
        ]}
      />
    </MovementCard>
  );
}
