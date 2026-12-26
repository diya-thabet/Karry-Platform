import { nextVersion, subscriptionOf } from "./factories";
import type { FakeState } from "./state";
import type { Subscription, Tenant } from "./types";

/**
 * Someone else saves the record meanwhile: a new version with `change`, so the version an open form or panel holds
 * is out of date (H-C1). Records without a version yet count as version 1.
 */
function changer<T extends { version?: string | null }>(list: T[], keyOf: (record: T) => string) {
  return (key: string, change: Partial<T> = {}) => {
    const index = list.findIndex((record) => keyOf(record) === key);
    const found = list[index];
    if (found) {
      list[index] = { ...found, ...change, version: nextVersion(found.version ?? '"1"') };
    }
  };
}

/** What the tests change behind the page's back, by collection: `api.elsewhere.sites(id, change)`. */
export function elsewhere(s: FakeState) {
  return {
    sites: changer(s.sites, (x) => x.id),
    materials: changer(s.materials, (x) => x.id),
    assets: changer(s.assets, (x) => x.id),
    users: changer(s.users, (x) => x.id),
    reviewItems: changer(s.reviewItems, (x) => x.id),
    integrityFlags: changer(s.integrityFlags, (x) => x.id),
    integrityRules: changer(s.integrityRules, (x) => x.rule),
    workOrders: changer(s.workOrders, (x) => x.id),
    plans: changer(s.plans, (x) => x.id),
    roles: changer(s.roles, (x) => x.code),
    /** A company's subscription for the operator console, by company ID. */
    subscriptions: (tenantId: string, change: Partial<Subscription>) => {
      const found = s.tenantSubscriptions[tenantId] ?? subscriptionOf();
      s.tenantSubscriptions[tenantId] = { ...found, ...change, version: nextVersion(found.version) };
    },
    /** The company settings. */
    tenant: (change: Partial<Tenant>) => {
      s.tenant = { ...s.tenant, ...change, version: nextVersion(s.tenant.version) };
    },
  };
}
