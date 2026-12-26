import type { CalibrationSummary, OpeningStock } from "../../fuel/api";
import { defaultRoles, integrityCatalog, nextVersion } from "./factories";
import type { ImportJob, Invoice, Meter, NonWorkingDay, Reading, Sent, ShiftPattern, Subscription, Tenant, Verification } from "./types";
import type { FakeApiOptions } from "./types";
import type { FuelPrice } from "../../fuel/prices";

/** The default rules' channels (ADR-0039 §2). */
const noticeChannels: Record<string, string[]> = {
  "review.rejected": ["in_app", "push"],
  "review.escalated": ["in_app", "digest"],
  "asset.unsafe": ["in_app", "push", "whatsapp", "sms"],
  "integrity.fraud_suspected": ["in_app", "digest", "whatsapp", "sms"],
  "integrity.missing_end": ["in_app", "digest"],
  "fuel.tank_variance": ["in_app", "digest", "whatsapp", "sms"],
  "report.monthly": ["in_app"],
  "notifications.messages_blocked": ["in_app"],
  "maintenance.part_to_order": ["in_app", "push", "digest"],
  "maintenance.order_overdue": ["in_app", "push", "digest"],
  "maintenance.work_scheduled": ["in_app", "push"],
  "maintenance.work_to_verify": ["in_app", "push", "digest"],
  "maintenance.service_due": ["in_app", "push", "digest"],
  "maintenance.breakdown_reported": ["in_app", "push", "digest"],
};

/** The company's notice rules (on unless the test switched them off) and the person's channel choices (all on at first). */
function noticeState(options: FakeApiOptions) {
  const noticeRules = Object.entries(noticeChannels).map(([type, channels]) => ({
    type, enabled: !(options.noticeRulesOff ?? []).includes(type), channels, changedAt: null as string | null, changedBy: null as string | null,
  }));
  const choices: Record<string, Record<string, boolean>> = Object.fromEntries(Object.entries(noticeChannels).map(([type, channels]) =>
    [type, Object.fromEntries(channels.filter((c) => c !== "in_app").map((c) => [c, true]))]));
  return {
    notices: [...(options.notices ?? [])],
    noticeRules,
    choices,
    preferences: () => noticeRules.map((rule) => ({ type: rule.type, ruleEnabled: rule.enabled, channels: { ...choices[rule.type] } })),
  };
}

/** What the maintenance figures, stops and charts answer from. */
function maintenanceFigures(options: FakeApiOptions) {
  return {
    issuedPieces: options.issuedPieces ?? [],
    downtime: structuredClone(options.downtime ?? []),
    moreWorkOrders: options.moreWorkOrders ?? false,
    kpis: structuredClone(options.kpis),
    backlog: structuredClone(options.backlog ?? { week: 0, month: 0, older: 0 }),
    stops: structuredClone(options.stops ?? []),
    notPlaced: structuredClone(options.notPlaced ?? []),
    trajectories: structuredClone(options.trajectories ?? []),
    replacements: structuredClone(options.replacements ?? []),
    upgradeLeads: structuredClone(options.upgradeLeads ?? []),
  };
}

/** The records the test gave, copied so the calls can change them. */
function records(options: FakeApiOptions) {
  return {
    roles: defaultRoles(),
    users: options.users ?? [],
    sites: [...(options.sites ?? [])],
    patterns: { ...options.patterns } as Record<string, ShiftPattern[]>,
    days: { ...options.days } as Record<string, NonWorkingDay[]>,
    materials: [...(options.materials ?? [])],
    stores: structuredClone(options.stores ?? []),
    keepers: structuredClone(options.keepers ?? {}),
    keeperCandidates: [...(options.keeperCandidates ?? [])],
    items: structuredClone(options.items ?? []),
    ...stockFigures(options),
    parts: [...(options.parts ?? [])],
    library: [...(options.library ?? [])],
    fitted: [...(options.fitted ?? [])],
    priceable: options.priceable ?? true,
    alerts: structuredClone(options.alerts ?? []),
    ...maintenanceFigures(options),
    bufferDays: 7,
    workOrders: structuredClone(options.workOrders ?? []),
    plans: structuredClone(options.plans ?? []),
    due: structuredClone(options.due ?? []),
    dueWindow: { days: 7, sharePercent: 10 },
    people: options.people ?? [{ subject: "mechanic-1", name: "Mourad Mécano" }, { subject: "abdel", name: "Abdel Planner" }],
    customers: [...(options.customers ?? [])],
    products: [...(options.products ?? [])],
    trucks: [...(options.trucks ?? [])],
    haulers: [...(options.haulers ?? [])],
    storages: [...(options.storages ?? [])],
    fuelPrices: [] as FuelPrice[],
    reconciliation: options.reconciliation,
    consumption: options.consumption,
    fuelDashboard: options.fuelDashboard,
    dashboard: options.dashboard,
    boards: options.boards,
    dips: [...(options.dips ?? [])],
    deliveries: [...(options.deliveries ?? [])],
    dispenses: [...(options.dispenses ?? [])],
    otherUses: [...(options.otherUses ?? [])],
    calibrations: [] as CalibrationSummary[],
    openingStocks: [] as OpeningStock[],
    numbering: { policy: "online_only", storedTareAllowed: false, version: '"1"', ...options.numbering },
    numberBlocks: [...(options.numberBlocks ?? [])],
    tickets: [...(options.tickets ?? [])],
    reversals: [...(options.reversals ?? [])],
    closes: [...(options.closes ?? [])],
    orders: [...(options.orders ?? [])],
    salesSettings: { orderTolerancePercent: options.orderTolerancePercent ?? 10 },
    priceLists: [...(options.priceLists ?? [])],
    integrityRules: [...(options.integrityRules ?? integrityCatalog())],
    integrityFlags: [...(options.integrityFlags ?? [])],
    policyVersions: [...(options.policyVersions ?? [])],
    assets: [...(options.assets ?? [])],
    meters: { ...options.meters } as Record<string, Meter[]>,
    readings: { ...options.readings } as Record<string, Reading[]>,
    meterEvents: {} as Record<string, unknown[]>,
    checklists: [...(options.checklists ?? [])],
    holds: [...(options.holds ?? [])],
    reviewItems: [...(options.reviewItems ?? [])],
    entries: [...(options.entries ?? [])],
    imports: [] as ImportJob[],
    devices: [...(options.devices ?? [])],
    supportSessions: [...(options.supportSessions ?? [])],
    operatorTenants: [...(options.operatorTenants ?? [])],
    tenantSubscriptions: { ...options.tenantSubscriptions } as Record<string, Subscription>,
    tenantInvoices: { ...options.tenantInvoices } as Record<string, Invoice[]>,
  };
}

/** What the tests read back: the calls the fake saw. */
function callLogs() {
  return {
    sent: [] as Sent[],
    requested: [] as string[],
    queueCalls: [] as { query: Record<string, string>; ifNoneMatch: string | null }[],
    decisions: [] as { action: string; ifMatch: string | null; body: unknown }[],
    settlements: [] as { action: string; ifMatch: string | null; body: unknown }[],
    supportCalls: [] as { method: string; path: string; header: string | null }[],
    auditCalls: [] as { path: string; query: Record<string, string> }[],
    entryCalls: [] as { query: Record<string, string> }[],
    shiftReportCalls: [] as Record<string, string>[],
  };
}

/** The signed-in company (Carrière A with the default settings unless the test changes them). */
function company(options: FakeApiOptions): Tenant {
  return {
    id: "0192f0c1-0000-7000-8000-0000000000a1", slug: "carriere-a", name: "Carrière A", createdAt: "2026-10-01T08:00:00Z",
    legalName: "Carrière A", primaryColour: null, language: "none", currency: "EUR", unitSystem: "metric", timeZone: "UTC",
    fiscalYearStartMonth: 1, logoUrl: null, settingsChangedAt: null, version: '"1"', ...options.tenant,
  };
}

/** Everything the fake API holds for one test: what the options gave, what calls changed since, and every call it saw. */
/** What the stores hold, their bins, and the receipts posted into them (the keys they came with, and answers lost on purpose). */
function stockFigures(options: FakeApiOptions) {
  return {
    stock: structuredClone(options.stock ?? {}),
    bins: structuredClone(options.bins ?? {}),
    openings: structuredClone(options.openings ?? {}),
    issues: structuredClone(options.issues ?? {}),
    returns: structuredClone(options.returns ?? {}),
    unposted: structuredClone(options.unposted ?? {}),
    signedDeliveries: structuredClone(options.signedDeliveries ?? {}),
    transfers: structuredClone(options.transfers ?? []),
    transferDestinations: options.transferDestinations ?? [],
    unpostedShort: { count: options.unpostedShort ?? 0 },
    adjustments: structuredClone(options.adjustments ?? {}),
    wornParts: structuredClone(options.wornParts ?? {}),
    binMoves: structuredClone(options.binMoves ?? {}),
    issueKeys: [] as string[],
    receiptKeys: [] as string[],
    receiptAnswersLost: { count: options.receiptAnswersLost ?? 0 },
  };
}

export function createState(options: FakeApiOptions) {
  const state = {
    ...records(options),
    ...noticeState(options),
    ...callLogs(),
    tenant: company(options),
    changes: 0,
    importSteps: 0,
    correctionWaits: options.correctionWaits ?? false,
    verification: { verification: null, verifiedBy: null, verifiedByName: null } as Verification,
    /** As the API: every saved change of the company settings (the logo included) is a new version (H-C1). */
    changed: (next: Partial<Tenant>) => {
      state.changes += 1;
      const settingsChangedAt = `2026-10-26T08:00:${String(state.changes).padStart(2, "0")}Z`;
      state.tenant = { ...state.tenant, ...next, settingsChangedAt, version: nextVersion(state.tenant.version) };
      return state.tenant;
    },
  };
  return state;
}

export type FakeState = ReturnType<typeof createState>;
