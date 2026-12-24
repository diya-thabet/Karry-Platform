import { Link } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockIssuePermission, StockReadPermission, takesGoods, type Issue, type Store } from "./api";
import { IssueCard } from "./IssueCard";
import { useIssues, useIssueTargets, useReturns } from "./issues";
import { useStore } from "./stockApi";

/** The parts that left a store, and what came back of them unused (US-P5-INV-05, US-P5-INV-06). */
export function IssuesPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <Issues store={store.data} />}
    </FeatureGate>
  );
}

function Issues({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const mayMove = can(StockIssuePermission) && takesGoods(store);
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />}
        title={t("portal.issues.title", { store: store.name })}
        titleTranslate="no"
        actions={mayMove && <Button asChild><Link to="/stock/stores/$storeId/issue" params={{ storeId: store.id }}>{t("portal.issues.new")}</Link></Button>}
      />
      <IssueList store={store} mayMove={mayMove} />
    </div>
  );
}

/** The issues, once their returns are known too: what is still out of each depends on both. */
function IssueList({ store, mayMove }: { store: Store; mayMove: boolean }) {
  const { t } = useTranslation();
  const issues = useIssues(store).data;
  const returns = useReturns(store).data;
  const nameOf = useTargetName();
  if (!issues || !returns) {
    return <PageSkeleton />;
  }

  return issues.length === 0 ? <EmptyState title={t("portal.issues.none")} /> : (
    <ul className="flex flex-col gap-4">
      {issues.map((issue) => <IssueCard key={issue.id} issue={issue} returns={returns} target={nameOf(issue)} store={mayMove ? store : null} />)}
    </ul>
  );
}

/** The number of the work order, or the code of the machine; one the person may not see is only called what it is. */
function useTargetName() {
  const { t } = useTranslation();
  const targets = useIssueTargets();
  return ({ workOrderId, assetId }: Issue) =>
    workOrderId ? targets.orderOf(workOrderId) ?? t("portal.issues.for.order") : targets.machineOf(assetId) ?? t("portal.issues.for.machine");
}
