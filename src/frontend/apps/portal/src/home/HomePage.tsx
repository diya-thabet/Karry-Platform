import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ArrowRight, FileSpreadsheet, Layers, MapPinned, Plus, Truck, UserPlus, Users } from "lucide-react";
import { useAuth } from "@karry/auth";
import { useTranslation } from "@karry/i18n";
import { buttonVariants, Card, EmptyState, PageHeader, StatCard } from "@karry/ui";
import { useAccess, useApi, useCurrentTenant } from "../app/api";
import { AssetsManagePermission, AssetsReadPermission } from "../assets/api";
import { ImportsPermission } from "../imports/api";
import { MaterialsReadPermission, useMaterials } from "../materials/api";
import { SitesManagePermission, SitesReadPermission, useSites } from "../sites/api";

type SiteSummary = NonNullable<ReturnType<typeof useSites>["data"]>[number];

const countLimit = 200;

/** A count as the card shows it; undefined while loading: the card shows a skeleton (UX-14). */
function countText(items: unknown[] | undefined, more = false) {
  if (items === undefined) {
    return undefined;
  }

  return more ? `${String(countLimit)}+` : String(items.length);
}

/** What the company has in Karry, each only for those who may see it. */
function useStats(activeSites: SiteSummary[] | undefined) {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const materials = useMaterials();
  const machines = useQuery({
    queryKey: ["assets", "home-count"],
    queryFn: async () => (await api.GET("/api/v1/assets", { params: { query: { limit: countLimit } } })).data,
    enabled: can(AssetsReadPermission),
  });
  const people = useQuery({
    queryKey: ["identity", "users", "home-count"],
    queryFn: async () => (await api.GET("/api/v1/identity/users", { params: { query: { limit: countLimit } } })).data,
    enabled: can("identity.users.read"),
  });

  const active = people.data?.items.filter((u) => u.status !== "deactivated");
  return [
    { permission: SitesReadPermission, key: "sites", icon: MapPinned, label: t("portal.home.sites"), value: countText(activeSites) },
    { permission: AssetsReadPermission, key: "machines", icon: Truck, label: t("portal.home.machines"), value: countText(machines.data?.items, Boolean(machines.data?.nextCursor)) },
    { permission: MaterialsReadPermission, key: "materials", icon: Layers, label: t("portal.home.materials"), value: countText(materials.data) },
    { permission: "identity.users.read", key: "people", icon: Users, label: t("portal.home.people"), value: countText(active, Boolean(people.data?.nextCursor)) },
  ].filter((stat) => can(stat.permission));
}

/** The next things to do, each only for those who may do it. */
function useActions() {
  const { t } = useTranslation();
  const { can } = useAccess();
  return ([
    { permission: ImportsPermission, to: "/settings/imports", icon: FileSpreadsheet, label: t("portal.home.action.import"), hint: t("portal.home.action.importHint") },
    { permission: SitesManagePermission, to: "/sites/new", icon: Plus, label: t("portal.home.action.site"), hint: t("portal.home.action.siteHint") },
    { permission: AssetsManagePermission, to: "/assets/new", icon: Truck, label: t("portal.home.action.machine"), hint: t("portal.home.action.machineHint") },
    { permission: "identity.users.manage", to: "/settings/users", icon: UserPlus, label: t("portal.home.action.people"), hint: t("portal.home.action.peopleHint") },
  ] as const).filter((action) => can(action.permission));
}

/**
 * The home page: what the company has in Karry (sites, machines, materials, people, each only for those who may see
 * it), the next things to do, and the sites. Counts stop at 200 ("200+"): the home page never pages through a list.
 */
export function HomePage() {
  const { tenant } = useCurrentTenant();
  const { loaded, can } = useAccess();
  const sites = useSites();
  const activeSites = sites.data?.filter((s) => s.status === "active");
  const stats = useStats(activeSites);
  const actions = useActions();
  const company = tenant?.name;
  const nothing = stats.length === 0 && actions.length === 0;
  return (
    <div className="flex flex-col gap-6">
      <Greeting company={company} />

      {loaded && nothing && <Welcome company={company} />}

      {stats.length > 0 && (
        <div className="grid grid-cols-2 gap-3 sm:gap-4 xl:grid-cols-4">
          {stats.map((stat) => <StatCard key={stat.key} icon={stat.icon} label={stat.label} value={stat.value} />)}
        </div>
      )}

      <div className="grid gap-6 lg:grid-cols-[minmax(0,2fr)_minmax(0,3fr)]">
        {actions.length > 0 && <ActionsCard actions={actions} />}
        {can(SitesReadPermission) && <SitesCard sites={activeSites ?? []} pending={sites.isPending} />}
      </div>
    </div>
  );
}

function Greeting({ company }: { company: string | undefined }) {
  const { t } = useTranslation();
  const { user } = useAuth();
  const firstName = user?.name.split(" ")[0] ?? "";
  return (
    <PageHeader
      title={firstName ? t("portal.home.hello", { name: firstName }) : t("portal.nav.home")}
      description={company === undefined ? undefined : t("portal.home.overview", { company })}
    />
  );
}

/** For someone who may see and do nothing here yet. */
function Welcome({ company }: { company: string | undefined }) {
  const { t } = useTranslation();
  return <EmptyState title={t("portal.home.welcome", { company: company ?? t("common.appName") })} />;
}

function ActionsCard({ actions }: { actions: ReturnType<typeof useActions> }) {
  const { t } = useTranslation();
  return (
    <Card title={t("portal.home.actions")} titleId="home-actions">
      <ul className="flex flex-col gap-1">
        {actions.map((action) => {
          const Icon = action.icon;
          return (
            <li key={action.to}>
              <Link to={action.to} className="group flex items-center gap-3 rounded-lg p-2 hover:bg-surface-muted">
                <span className="flex size-9 shrink-0 items-center justify-center rounded-lg bg-primary-soft text-primary">
                  <Icon aria-hidden className="size-4" />
                </span>
                <span className="flex min-w-0 flex-1 flex-col">
                  <span className="text-sm font-medium text-text">{action.label}</span>
                  <span className="text-xs text-text-muted">{action.hint}</span>
                </span>
                <ArrowRight aria-hidden className="size-4 text-text-muted group-hover:text-primary rtl:-scale-x-100" />
              </Link>
            </li>
          );
        })}
      </ul>
    </Card>
  );
}

function SitesCard({ sites, pending }: { sites: SiteSummary[]; pending: boolean }) {
  const { t } = useTranslation();
  return (
    <Card
      title={t("portal.home.yourSites")}
      titleId="home-sites"
      actions={<Link to="/sites" className={buttonVariants({ variant: "ghost" })}>{t("portal.home.allSites")}</Link>}
    >
      {sites.length > 0
        ? (
          <ul className="flex flex-col divide-y divide-divider">
            {sites.slice(0, 6).map((site) => (
              <li key={site.id}>
                <Link to="/sites/$siteId" params={{ siteId: site.id }} className="flex items-center justify-between gap-3 py-3 hover:text-primary">
                  <span className="flex min-w-0 flex-col">
                    <span className="truncate text-sm font-medium" translate="no">{site.name}</span>
                    <span className="text-xs text-text-muted">{`${site.code} · ${t(`portal.sites.type.${site.type}`)} · ${site.address.city}`}</span>
                  </span>
                  <ArrowRight aria-hidden className="size-4 shrink-0 text-text-muted rtl:-scale-x-100" />
                </Link>
              </li>
            ))}
          </ul>
        )
        : <p className="text-sm text-text-muted">{pending ? t("common.loading") : t("portal.home.noSites")}</p>}
    </Card>
  );
}
