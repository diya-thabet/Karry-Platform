import { createRootRouteWithContext, createRoute, createRouter, redirect, type RouterHistory } from "@tanstack/react-router";
import { AssetPage, AssetsPage } from "./assets/AssetsPages";
import { AuditPage } from "./audit/AuditPage";
import { ChecklistPage, ChecklistsPage } from "./checklists/ChecklistsPages";
import { HoldsPage } from "./holds/HoldsPage";
import { PlanPage } from "./billing/PlanPage";
import { HomePage } from "./home/HomePage";
import { ImportsPage } from "./imports/ImportsPage";
import { ReportsPage } from "./reports/ReportsPage";
import { ComingSoon } from "./shell/Placeholders";
import { AlertsPage } from "./maintenance/AlertsPage";
import { NewWorkOrderPage } from "./maintenance/NewWorkOrderPage";
import { OverviewPage } from "./maintenance/OverviewPage";
import { ServicePlanPage } from "./maintenance/ServicePlanPage";
import { StopsPage } from "./maintenance/StopsPage";
import { PlansPage } from "./maintenance/PlansPage";
import { WorkOrderPage } from "./maintenance/WorkOrderPage";
import { WorkOrdersPage } from "./maintenance/WorkOrdersPage";
import { LibraryPage } from "./maintenance/LibraryPage";
import { PartPage } from "./maintenance/PartPage";
import { PartsPage } from "./maintenance/PartsPage";
import { MaterialPage, MaterialsPage } from "./materials/MaterialsPages";
import { AdjustmentsPage } from "./stock/AdjustmentsPage";
import { IssuePage } from "./stock/IssuePage";
import { IssuesPage } from "./stock/IssuesPage";
import { ItemPage } from "./stock/ItemPage";
import { ItemsPage } from "./stock/ItemsPage";
import { OpeningsPage } from "./stock/OpeningsPage";
import { ReceivePage } from "./stock/ReceivePage";
import { StorePage } from "./stock/StorePage";
import { StoreStockPage } from "./stock/StoreStockPage";
import { StoresPage } from "./stock/StoresPage";
import { BinMovesPage } from "./stock/BinMovesPage";
import { DeliveriesPage } from "./stock/DeliveriesPage";
import { TransferNewPage } from "./stock/TransferNewPage";
import { TransferPage } from "./stock/TransferPage";
import { TransfersPage } from "./stock/TransfersPage";
import { UnpostedPage } from "./stock/UnpostedPage";
import { WornPartsPage } from "./stock/WornPartsPage";
import { CustomerPage, CustomersPage, PriceListsPage, ProductPage, ProductsPage } from "./sales/SalesPages";
import { HaulersPage } from "./weighbridge/HaulersPage";
import { TruckPage, TrucksPage } from "./weighbridge/TrucksPages";
import { FuelDashboardPage } from "./fuel/DashboardPage";
import { StoragePage } from "./fuel/StoragePage";
import { StoragesPage } from "./fuel/StoragesPage";
import { NumberingPage } from "./weighbridge/NumberingPage";
import { ReversalsPage } from "./weighbridge/ReversalsPage";
import { OrdersPage } from "./sales/OrdersPage";
import { TicketPage, TicketsPage } from "./weighbridge/TicketsPages";
import { RoiPage } from "./operator/RoiPage";
import { TenantPage } from "./operator/TenantPage";
import { TenantsPage } from "./operator/TenantsPage";
import { sections } from "./shell/sections";
import { RoleEditorPage, RolesPage } from "./settings/RolesPages";
import { Shell, ShellNotFound } from "./shell/Shell";
import { CompanyPage } from "./settings/CompanyPage";
import { CasePage } from "./integrity/CasePage";
import { CasesPage } from "./integrity/CasesPage";
import { DashboardPage } from "./integrity/DashboardPage";
import { FlagsPage } from "./integrity/FlagsPage";
import { RulesPage } from "./integrity/RulesPage";
import { PoliciesPage } from "./verification/PoliciesPage";
import { NotificationsPage } from "./notifications/NotificationsPage";
import { HelpPage } from "./help/HelpPage";
import { MessagesPage } from "./notifications/MessagesPage";
import { ExportPage } from "./settings/ExportPage";
import { NoticeRulesPage } from "./notifications/RulesPage";
import { BoardPage } from "./verification/BoardPage";
import { EntryHistoryPage } from "./verification/EntryHistory";
import { QueuePage } from "./verification/QueuePage";
import { SettingsPage } from "./settings/SettingsPage";
import { SupportPage } from "./settings/SupportPage";
import { TabletsPage } from "./settings/TabletsPage";
import { UsersPage } from "./settings/UsersPage";
import { SitePage, SitesPage } from "./sites/SitesPages";

/** Who the router serves: a platform operator without a company gets the operator console (ADR-0029 §5). */
export interface PortalContext {
  operator: boolean;
  /** The company of the operator's last support visit: back in the console, its page opens instead of the list. */
  lastCompany?: string | undefined;
}

const root = createRootRouteWithContext<PortalContext>()({ component: Shell, notFoundComponent: ShellNotFound });

// A company's screens: a platform operator is sent to the console instead.
const company = createRoute({
  getParentRoute: () => root,
  id: "company",
  beforeLoad: ({ context }) => {
    if (context.operator && context.lastCompany) {
      redirect({ to: "/operator/companies/$tenantId", params: { tenantId: context.lastCompany }, throw: true });
    }

    if (context.operator) {
      redirect({ to: "/operator", throw: true });
    }
  },
});

// The operator console: Karry staff on the platform address, never a company's people.
const operatorArea = createRoute({
  getParentRoute: () => root,
  id: "operator",
  beforeLoad: ({ context }) => {
    if (!context.operator) {
      redirect({ to: "/", throw: true });
    }
  },
});
const companies = createRoute({ getParentRoute: () => operatorArea, path: "/operator", component: TenantsPage });
const operatorRoi = createRoute({ getParentRoute: () => operatorArea, path: "/operator/roi", component: RoiPage });
const operatorCompany = createRoute({
  getParentRoute: () => operatorArea,
  path: "/operator/companies/$tenantId",
  component: function OperatorCompany() {
    const { tenantId } = operatorCompany.useParams();
    return <TenantPage tenantId={tenantId} />;
  },
});
const routes = sections
  .filter((section) => !["/", "/settings", "/sites", "/assets", "/audit", "/review", "/reports", "/weighbridge", "/sales/orders", "/maintenance/parts", "/stock/stores", "/stock/items"].includes(section.path))
  .map((section) => createRoute({ getParentRoute: () => company, path: section.path, component: () => <ComingSoon titleKey={section.key} /> }));

const home = createRoute({ getParentRoute: () => company, path: "/", component: HomePage });
const audit = createRoute({ getParentRoute: () => company, path: "/audit", component: AuditPage });
const review = createRoute({ getParentRoute: () => company, path: "/review", component: QueuePage });
const reports = createRoute({ getParentRoute: () => company, path: "/reports", component: ReportsPage });
const board = createRoute({ getParentRoute: () => company, path: "/review/board", component: BoardPage });
const entryHistory = createRoute({ getParentRoute: () => company, path: "/review/history", component: EntryHistoryPage });
const notifications = createRoute({ getParentRoute: () => company, path: "/notifications", component: NotificationsPage });
const settings = createRoute({ getParentRoute: () => company, path: "/settings", component: SettingsPage });
const roles = createRoute({ getParentRoute: () => company, path: "/settings/roles", component: RolesPage });
const newRole = createRoute({ getParentRoute: () => company, path: "/settings/roles/new", component: () => <RoleEditorPage /> });
const role = createRoute({
  getParentRoute: () => company,
  path: "/settings/roles/$code",
  component: function Role() {
    const { code } = role.useParams();
    return <RoleEditorPage code={code} />;
  },
});
const users = createRoute({ getParentRoute: () => company, path: "/settings/users", component: UsersPage });
const plan = createRoute({ getParentRoute: () => company, path: "/settings/plan", component: PlanPage });
const imports = createRoute({ getParentRoute: () => company, path: "/settings/imports", component: ImportsPage });
const tablets = createRoute({ getParentRoute: () => company, path: "/settings/tablets", component: TabletsPage });
const support = createRoute({ getParentRoute: () => company, path: "/settings/support", component: SupportPage });
const companySettings = createRoute({ getParentRoute: () => company, path: "/settings/company", component: CompanyPage });
const integrityRules = createRoute({ getParentRoute: () => company, path: "/settings/integrity", component: RulesPage });
const reviewPolicies = createRoute({ getParentRoute: () => company, path: "/settings/review-policies", component: PoliciesPage });
const noticeRules = createRoute({ getParentRoute: () => company, path: "/settings/notifications", component: NoticeRulesPage });
const dataExport = createRoute({ getParentRoute: () => company, path: "/settings/export", component: ExportPage });
const help = createRoute({ getParentRoute: () => company, path: "/help", component: HelpPage });
const phoneMessages = createRoute({ getParentRoute: () => company, path: "/settings/messages", component: MessagesPage });
const maintenance = createRoute({ getParentRoute: () => company, path: "/maintenance/parts", component: PartsPage });
const alerts = createRoute({ getParentRoute: () => company, path: "/maintenance/alerts", component: AlertsPage });
const overview = createRoute({ getParentRoute: () => company, path: "/maintenance/overview", component: OverviewPage });
const stops = createRoute({ getParentRoute: () => company, path: "/maintenance/stops", component: StopsPage });
const workOrders = createRoute({ getParentRoute: () => company, path: "/maintenance/work-orders", component: WorkOrdersPage });
const newWorkOrder = createRoute({ getParentRoute: () => company, path: "/maintenance/work-orders/new", component: NewWorkOrderPage });
const workOrder = createRoute({
  getParentRoute: () => company,
  path: "/maintenance/work-orders/$workOrderId",
  component: function WorkOrderRoute() {
    const { workOrderId } = workOrder.useParams();
    return <WorkOrderPage key={workOrderId} workOrderId={workOrderId} />;
  },
});
const servicePlans = createRoute({ getParentRoute: () => company, path: "/maintenance/plans", component: PlansPage });
const newServicePlan = createRoute({ getParentRoute: () => company, path: "/maintenance/plans/new", component: function NewPlanRoute() { return <ServicePlanPage planId={null} />; } });
const servicePlan = createRoute({
  getParentRoute: () => company,
  path: "/maintenance/plans/$planId",
  component: function PlanRoute() {
    const { planId } = servicePlan.useParams();
    return <ServicePlanPage key={planId} planId={planId} />;
  },
});
const library = createRoute({ getParentRoute: () => company, path: "/maintenance/parts/library", component: LibraryPage });
const newPart = createRoute({ getParentRoute: () => company, path: "/maintenance/parts/new", component: () => <PartPage /> });
const knownPart = createRoute({
  getParentRoute: () => company,
  path: "/maintenance/parts/$partId",
  component: function KnownPartRoute() {
    const { partId } = knownPart.useParams();
    return <PartPage key={partId} partId={partId} />;
  },
});
const stores = createRoute({ getParentRoute: () => company, path: "/stock/stores", component: StoresPage });
const newStore = createRoute({ getParentRoute: () => company, path: "/stock/stores/new", component: () => <StorePage /> });
const oneStore = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId",
  component: function OneStore() {
    const { storeId } = oneStore.useParams();
    return <StorePage key={storeId} storeId={storeId} />;
  },
});
const storeStock = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/stock",
  component: function StoreStock() {
    const { storeId } = storeStock.useParams();
    return <StoreStockPage key={storeId} storeId={storeId} />;
  },
});
const receive = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/receive",
  component: function Receive() {
    const { storeId } = receive.useParams();
    return <ReceivePage key={storeId} storeId={storeId} />;
  },
});
const openings = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/openings",
  component: function Openings() {
    const { storeId } = openings.useParams();
    return <OpeningsPage key={storeId} storeId={storeId} />;
  },
});
const issues = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/issues",
  component: function Issues() {
    const { storeId } = issues.useParams();
    return <IssuesPage key={storeId} storeId={storeId} />;
  },
});
const issue = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/issue",
  component: function Issue() {
    const { storeId } = issue.useParams();
    return <IssuePage key={storeId} storeId={storeId} />;
  },
});
const transfers = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/transfers",
  component: function Transfers() {
    const { storeId } = transfers.useParams();
    return <TransfersPage key={storeId} storeId={storeId} />;
  },
});
const newTransfer = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/transfer",
  component: function NewTransfer() {
    const { storeId } = newTransfer.useParams();
    return <TransferNewPage key={storeId} storeId={storeId} />;
  },
});
const oneTransfer = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/transfers/$transferId",
  component: function OneTransfer() {
    const { storeId, transferId } = oneTransfer.useParams();
    return <TransferPage key={transferId} storeId={storeId} transferId={transferId} />;
  },
});
const signedDeliveries = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/signed-deliveries",
  component: function SignedDeliveries() {
    const { storeId } = signedDeliveries.useParams();
    return <DeliveriesPage key={storeId} storeId={storeId} />;
  },
});
const unposted = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/signed-issues",
  component: function SignedIssues() {
    const { storeId } = unposted.useParams();
    return <UnpostedPage key={storeId} storeId={storeId} />;
  },
});
const adjustments = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/adjustments",
  component: function Adjustments() {
    const { storeId } = adjustments.useParams();
    return <AdjustmentsPage key={storeId} storeId={storeId} />;
  },
});
const binMoves = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/bin-moves",
  component: function BinMoves() {
    const { storeId } = binMoves.useParams();
    return <BinMovesPage key={storeId} storeId={storeId} />;
  },
});
const wornParts = createRoute({
  getParentRoute: () => company,
  path: "/stock/stores/$storeId/worn-parts",
  component: function WornParts() {
    const { storeId } = wornParts.useParams();
    return <WornPartsPage key={storeId} storeId={storeId} />;
  },
});
const items = createRoute({ getParentRoute: () => company, path: "/stock/items", component: ItemsPage });
const newItem = createRoute({ getParentRoute: () => company, path: "/stock/items/new", component: () => <ItemPage /> });
const oneItem = createRoute({
  getParentRoute: () => company,
  path: "/stock/items/$itemId",
  component: function OneItem() {
    const { itemId } = oneItem.useParams();
    return <ItemPage key={itemId} itemId={itemId} />;
  },
});
const materials = createRoute({ getParentRoute: () => company, path: "/settings/materials", component: MaterialsPage });
const newMaterial = createRoute({ getParentRoute: () => company, path: "/settings/materials/new", component: () => <MaterialPage /> });
const material = createRoute({
  getParentRoute: () => company,
  path: "/settings/materials/$materialId",
  component: function Material() {
    const { materialId } = material.useParams();
    return <MaterialPage key={materialId} materialId={materialId} />;
  },
});
const customers = createRoute({ getParentRoute: () => company, path: "/settings/customers", component: CustomersPage });
const newCustomer = createRoute({ getParentRoute: () => company, path: "/settings/customers/new", component: () => <CustomerPage /> });
const customer = createRoute({
  getParentRoute: () => company,
  path: "/settings/customers/$customerId",
  component: function Customer() {
    const { customerId } = customer.useParams();
    return <CustomerPage key={customerId} customerId={customerId} />;
  },
});
const products = createRoute({ getParentRoute: () => company, path: "/settings/products", component: ProductsPage });
const newProduct = createRoute({ getParentRoute: () => company, path: "/settings/products/new", component: () => <ProductPage /> });
const product = createRoute({
  getParentRoute: () => company,
  path: "/settings/products/$productId",
  component: function Product() {
    const { productId } = product.useParams();
    return <ProductPage key={productId} productId={productId} />;
  },
});
const trucks = createRoute({ getParentRoute: () => company, path: "/settings/trucks", component: TrucksPage });
const weighbridgeTickets = createRoute({ getParentRoute: () => company, path: "/weighbridge", component: TicketsPage });
const weighbridgeTicket = createRoute({
  getParentRoute: () => company,
  path: "/weighbridge/tickets/$ticketId",
  component: function ScaleTicket() {
    const { ticketId } = weighbridgeTicket.useParams();
    return <TicketPage ticketId={ticketId} />;
  },
});
const weighbridgeReversals = createRoute({ getParentRoute: () => company, path: "/weighbridge/reversals", component: ReversalsPage });
const salesOrders = createRoute({ getParentRoute: () => company, path: "/sales/orders", component: OrdersPage });
const numbering = createRoute({ getParentRoute: () => company, path: "/settings/numbering", component: NumberingPage });
const newTruck = createRoute({ getParentRoute: () => company, path: "/settings/trucks/new", component: () => <TruckPage /> });
const truck = createRoute({
  getParentRoute: () => company,
  path: "/settings/trucks/$truckId",
  component: function Truck() {
    const { truckId } = truck.useParams();
    return <TruckPage key={truckId} truckId={truckId} />;
  },
});
const fuelStorages = createRoute({ getParentRoute: () => company, path: "/settings/fuel-storages", component: StoragesPage });
const fuelStorage = createRoute({
  getParentRoute: () => company,
  path: "/settings/fuel-storages/$storageId",
  component: function FuelStorage() {
    const { storageId } = fuelStorage.useParams();
    return <StoragePage key={storageId} storageId={storageId} />;
  },
});
const haulers = createRoute({ getParentRoute: () => company, path: "/settings/haulers", component: HaulersPage });
const priceLists = createRoute({ getParentRoute: () => company, path: "/settings/price-lists", component: PriceListsPage });
const checklists = createRoute({ getParentRoute: () => company, path: "/settings/checklists", component: ChecklistsPage });
const newChecklist = createRoute({ getParentRoute: () => company, path: "/settings/checklists/new", component: () => <ChecklistPage /> });
const checklist = createRoute({
  getParentRoute: () => company,
  path: "/settings/checklists/$assetType",
  component: function Checklist() {
    const { assetType } = checklist.useParams();
    return <ChecklistPage key={assetType} assetType={assetType} />;
  },
});
const sites = createRoute({ getParentRoute: () => company, path: "/sites", component: SitesPage });
const newSite = createRoute({ getParentRoute: () => company, path: "/sites/new", component: () => <SitePage /> });
const site = createRoute({
  getParentRoute: () => company,
  path: "/sites/$siteId",
  component: function Site() {
    const { siteId } = site.useParams();
    return <SitePage key={siteId} siteId={siteId} />;
  },
});

const assets = createRoute({ getParentRoute: () => company, path: "/assets", component: AssetsPage });
const holds = createRoute({ getParentRoute: () => company, path: "/assets/holds", component: HoldsPage });
const integrityFlags = createRoute({
  getParentRoute: () => company,
  path: "/assets/integrity",
  component: FlagsPage,
  validateSearch: (search: Record<string, unknown>): { rule?: string } => (typeof search.rule === "string" ? { rule: search.rule } : {}),
});
const fuelDashboard = createRoute({ getParentRoute: () => company, path: "/assets/fuel", component: FuelDashboardPage });
const integrityCases = createRoute({ getParentRoute: () => company, path: "/assets/integrity/cases", component: CasesPage });
const integrityCase = createRoute({
  getParentRoute: () => company,
  path: "/assets/integrity/cases/$caseId",
  component: function IntegrityCaseRoute() {
    const { caseId } = integrityCase.useParams();
    return <CasePage key={caseId} caseId={caseId} />;
  },
});
const integrityDashboard = createRoute({ getParentRoute: () => company, path: "/assets/integrity/dashboard", component: DashboardPage });
const newAsset = createRoute({ getParentRoute: () => company, path: "/assets/new", component: () => <AssetPage /> });
const asset = createRoute({
  getParentRoute: () => company,
  path: "/assets/$assetId",
  component: function Asset() {
    const { assetId } = asset.useParams();
    return <AssetPage key={assetId} assetId={assetId} />;
  },
});

/** A company user's portal (not the operator console): the context when none is given. */
const companyPortal: PortalContext = Object.freeze({ operator: false });

export function createPortalRouter(history?: RouterHistory, context: PortalContext = companyPortal) {
  return createRouter({
    routeTree: root.addChildren([
      company.addChildren([
        home, ...routes, audit, review, reports, board, entryHistory, notifications, settings, roles, newRole, role, users, plan, imports, tablets, support, companySettings, integrityRules, reviewPolicies, noticeRules, phoneMessages, dataExport, help, materials, newMaterial, material, stores, newStore, oneStore, storeStock, receive, openings, issues, issue, transfers, newTransfer, oneTransfer, signedDeliveries, unposted, binMoves, adjustments, wornParts, items, newItem, oneItem, customers, newCustomer, customer, products, newProduct, product, priceLists, trucks, numbering, weighbridgeTickets, weighbridgeTicket, weighbridgeReversals, salesOrders, newTruck, truck, haulers, fuelStorages, fuelStorage, checklists, newChecklist, checklist, sites, newSite, site, assets, holds, integrityFlags, integrityDashboard, integrityCases, integrityCase, fuelDashboard, newAsset, asset, maintenance, alerts, overview, stops, workOrders, newWorkOrder, workOrder, servicePlans, newServicePlan, servicePlan, library, newPart, knownPart,
      ]),
      operatorArea.addChildren([companies, operatorRoi, operatorCompany]),
    ]),
    context,
    ...(history ? { history } : {}),
  });
}

declare module "@tanstack/react-router" {
  interface Register {
    router: ReturnType<typeof createPortalRouter>;
  }
}
