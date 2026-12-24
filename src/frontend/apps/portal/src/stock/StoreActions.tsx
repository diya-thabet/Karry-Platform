import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useAccess, useEntitlement } from "../app/api";
import { useWaitingDeliveries } from "./deliveries";
import { comingTo, useTransfers } from "./transfers";
import { useBins } from "./stockApi";
import { useUnposted } from "./unposted";
import { MultiStoreFeature, StockIssuePermission, StockReceivePermission, takesGoods, type Store } from "./api";

/** The way to the transfers, with how many are coming; a plan with one store keeps it only while there are some. */
function useTransfersLink(store: Store) {
  const { t } = useTranslation();
  const transfers = useTransfers(store).data ?? [];
  const coming = comingTo(store, transfers).length;
  const sharesStock = useEntitlement(MultiStoreFeature).included && takesGoods(store);
  return { label: coming > 0 ? t("portal.transfers.openCount", { count: coming }) : t("portal.transfers.open"), shown: sharesStock || transfers.length > 0 };
}

/** The papers of a store, and what this person may post in it: a quarantine store has worn parts, any other goods and issues. */
export function StoreActions({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const goods = takesGoods(store);
  const waiting = (useUnposted(store).data ?? []).filter((one) => one.status === "open").length;
  const hasBins = (useBins(store).data ?? []).some((bin) => bin.status === "active");
  const toPrice = useWaitingDeliveries(store).length;
  const transfers = useTransfersLink(store);
  const links = [
    { to: "/stock/stores/$storeId/worn-parts", label: t("portal.worn.open"), shown: store.kind === "quarantine" },
    { to: "/stock/stores/$storeId/openings", label: t("portal.openings.open"), shown: store.kind !== "quarantine" },
    { to: "/stock/stores/$storeId/adjustments", label: t("portal.adjustments.open"), shown: true },
    { to: "/stock/stores/$storeId/bin-moves", label: t("portal.binMoves.open"), shown: hasBins },
    { to: "/stock/stores/$storeId/issues", label: t("portal.issues.open"), shown: store.kind !== "quarantine" },
    { to: "/stock/stores/$storeId/transfers", ...transfers },
    { to: "/stock/stores/$storeId/signed-deliveries", label: toPrice > 0 ? t("portal.deliveries.openCount", { count: toPrice }) : t("portal.deliveries.open"), shown: goods || toPrice > 0 },
    { to: "/stock/stores/$storeId/signed-issues", label: waiting > 0 ? t("portal.unposted.openCount", { count: waiting }) : t("portal.unposted.open"), shown: true },
    { to: "/stock/stores/$storeId/issue", label: t("portal.issues.new"), shown: goods && can(StockIssuePermission) },
    { to: "/stock/stores/$storeId/receive", label: t("portal.receive.open"), shown: goods && can(StockReceivePermission) },
  ] as const;
  return (
    <div className="flex flex-wrap gap-3">
      {links.filter((link) => link.shown).map((link) => (
        <Button key={link.to} asChild variant={link.to.endsWith("/receive") ? "primary" : "secondary"}>
          <Link to={link.to} params={{ storeId: store.id }}>{link.label}</Link>
        </Button>
      ))}
    </div>
  );
}
