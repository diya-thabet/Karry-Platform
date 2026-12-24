import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useAccess } from "../app/api";
import { useWaitingDeliveries } from "./deliveries";
import { useUnposted } from "./unposted";
import { StockIssuePermission, StockReceivePermission, takesGoods, type Store } from "./api";

/** The papers of a store, and what this person may post in it: a quarantine store has worn parts, any other goods and issues. */
export function StoreActions({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const goods = takesGoods(store);
  const waiting = (useUnposted(store).data ?? []).filter((one) => one.status === "open").length;
  const toPrice = useWaitingDeliveries(store).length;
  const links = [
    { to: "/stock/stores/$storeId/worn-parts", label: t("portal.worn.open"), shown: store.kind === "quarantine" },
    { to: "/stock/stores/$storeId/openings", label: t("portal.openings.open"), shown: store.kind !== "quarantine" },
    { to: "/stock/stores/$storeId/adjustments", label: t("portal.adjustments.open"), shown: true },
    { to: "/stock/stores/$storeId/issues", label: t("portal.issues.open"), shown: store.kind !== "quarantine" },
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
