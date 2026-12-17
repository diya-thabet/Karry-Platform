/** Portal sections in their sidebar groups (navigation driven by permissions and plan from P1.9/P1.10). */
export const sections = [
  { path: "/", key: "portal.nav.home", group: "operations" },
  { path: "/sites", key: "portal.nav.sites", group: "operations" },
  { path: "/assets", key: "portal.nav.assets", group: "operations" },
  { path: "/maintenance/parts", key: "portal.nav.maintenance", group: "operations" },
  { path: "/stock/stores", key: "portal.nav.stock", group: "operations" },
  { path: "/stock/items", key: "portal.nav.items", group: "operations" },
  { path: "/weighbridge", key: "portal.nav.weighbridge", group: "operations" },
  { path: "/sales/orders", key: "portal.nav.orders", group: "operations" },
  { path: "/review", key: "portal.nav.review", group: "operations" },
  { path: "/reports", key: "portal.nav.reports", group: "operations" },
  { path: "/audit", key: "portal.nav.audit", group: "administration" },
  { path: "/settings", key: "portal.nav.settings", group: "administration" },
] as const;

export type SectionKey = (typeof sections)[number]["key"];
