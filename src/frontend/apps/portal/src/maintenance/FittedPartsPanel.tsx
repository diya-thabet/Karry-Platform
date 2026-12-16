import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState } from "@karry/ui";
import { useAccess, useEntitlements } from "../app/api";
import type { Asset } from "../assets/api";
import { MaintenanceFeature, usePartText } from "./api";
import { FitPartForm } from "./FitPartForm";
import { LifeBars } from "./LifeBars";
import { InstallationsManagePermission, InstallationsReadPermission, ratedShare, useFittedParts, type FittedPart } from "./installed";
import { Remaining } from "./Remaining";
import { TakeOffForm } from "./TakeOffForm";

/** The wear parts on a machine, for those who may see them and whose plan has maintenance. */
export function FittedPartsPanel({ asset }: { asset: Asset }) {
  const { can } = useAccess();
  const { includes } = useEntitlements();
  return can(InstallationsReadPermission) && includes(MaintenanceFeature) ? <FittedParts asset={asset} /> : null;
}

/** Which form is open: fitting a new part, taking one off, or none. */
type Open = "fit" | FittedPart | null;

function FittedParts({ asset }: { asset: Asset }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const fitted = useFittedParts(asset);
  const [open, setOpen] = useState<Open>(null);
  const manage = can(InstallationsManagePermission) && asset.status !== "disposed";
  const close = () => { setOpen(null); };

  return (
    <section aria-labelledby="asset-fitted-parts" className="flex max-w-4xl flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)]">
      <h2 id="asset-fitted-parts" className="text-base font-semibold">{t("portal.installed.title")}</h2>
      {manage && open === null && <div><Button onClick={() => { setOpen("fit"); }}>{t("portal.installed.fit")}</Button></div>}
      <OpenForm asset={asset} open={open} priceable={fitted.data?.priceable ?? false} close={close} />
      <LifeBars parts={fitted.data?.items ?? []} />
      <FittedTable rows={fitted.data?.items ?? []} loading={fitted.isPending} takeOff={manage ? setOpen : null} />
    </section>
  );
}

function OpenForm({ asset, open, priceable, close }: { asset: Asset; open: Open; priceable: boolean; close: () => void }) {
  if (open === null) {
    return null;
  }

  return open === "fit" ? <FitPartForm asset={asset} priceable={priceable} close={close} /> : <TakeOffForm key={open.id} fitted={open} close={close} />;
}

/** Days, money and lives as people read them. */
function useFittedText() {
  const { t, i18n } = useTranslation();
  const lives = usePartText().lives;
  const day = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(value));
  return {
    day,
    lives,
    money: (part: FittedPart) =>
      part.costAmount == null || !part.costCurrency ? "—" : new Intl.NumberFormat(intlLocale(i18n.language), { style: "currency", currency: part.costCurrency }).format(Number(part.costAmount)),
    state: (part: FittedPart) =>
      part.removal ? t("portal.installed.removedOnDay", { day: day(part.removal.facts.removedAt), reason: t(`portal.installed.reason.${part.removal.facts.reason}`) }) : t("portal.installed.onMachine"),
  };
}

function Lasted({ fitted }: { fitted: FittedPart }) {
  const { t } = useTranslation();
  const text = useFittedText();
  const share = ratedShare(fitted);
  if (!fitted.removal) {
    return <span>—</span>;
  }

  const estimated = fitted.part.estimated === true || fitted.removal.achieved.some((life) => life.estimated);
  return (
    <span className="flex flex-col">
      <span>{text.lives(fitted.removal.achieved)}</span>
      {share !== null && <span className="text-sm text-text-muted">{t("portal.installed.share", { share })}</span>}
      {estimated && <span className="text-sm text-text-muted">{t("portal.installed.estimated")}</span>}
    </span>
  );
}

function FittedTable({ rows, loading, takeOff }: { rows: FittedPart[]; loading: boolean; takeOff: ((part: FittedPart) => void) | null }) {
  const { t } = useTranslation();
  const text = useFittedText();
  const priced = rows.some((row) => row.costAmount != null);
  const columns = [
    { key: "position", header: t("portal.installed.position"), cell: (row: FittedPart) => <span translate="no">{row.part.position}</span> },
    { key: "part", header: t("portal.installed.part"), cell: (row: FittedPart) => <span translate="no">{[row.part.partName, row.part.serialNumber].filter(Boolean).join(" · ")}</span> },
    { key: "fitted", header: t("portal.installed.fittedOn"), cell: (row: FittedPart) => text.day(row.part.installedAt) },
    { key: "rated", header: t("portal.installed.rated"), cell: (row: FittedPart) => text.lives(row.part.ratedLives) },
    { key: "state", header: t("portal.installed.state"), cell: (row: FittedPart) => text.state(row) },
    { key: "left", header: t("portal.installed.left"), cell: (row: FittedPart) => <Remaining fitted={row} /> },
    { key: "lasted", header: t("portal.installed.lasted"), cell: (row: FittedPart) => <Lasted fitted={row} /> },
    ...(priced ? [{ key: "cost", header: t("portal.installed.cost"), cell: (row: FittedPart) => text.money(row) }] : []),
    ...(takeOff ? [{
      key: "action",
      header: t("portal.installed.action"),
      cell: (row: FittedPart) => row.removal ? null : (
        <Button variant="secondary" aria-label={t("portal.installed.takeOffNamed", { part: row.part.partName, position: row.part.position })} onClick={() => { takeOff(row); }}>
          {t("portal.installed.takeOff")}
        </Button>
      ),
    }] : []),
  ];

  return (
    <DataTable<FittedPart>
      caption={t("portal.installed.title")}
      rows={rows}
      rowKey={(row) => row.id}
      loading={loading}
      empty={<EmptyState title={t("portal.installed.none")} />}
      columns={columns}
    />
  );
}
