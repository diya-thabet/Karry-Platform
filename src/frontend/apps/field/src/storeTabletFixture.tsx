import "fake-indexeddb/auto";
import { fireEvent, render, screen } from "@testing-library/react";
import { generateDeviceKey, importPinKey, pinVerifier, publicJwk, toBase64 } from "@karry/crypto";
import { createI18n, I18nProvider } from "@karry/i18n";
import { openOfflineDb, type DeviceRecord, type KarryOfflineDb } from "@karry/offline";
import { ThemeProvider } from "@karry/ui";
import type { QrScanner } from "./machines";
import type { FormEnvironment } from "./StartShift";
import { StoreHome } from "./StoreHome";

const site = "0197abcd-0000-7000-8000-000000005001";
export const store = { id: "0197abcd-0000-7000-8000-00000000a001", name: "Magasin Nord", kind: "site", bins: [{ id: "0197abcd-0000-7000-8000-00000000f001", code: "A-01", name: null }] };
export const order = "0197abcd-0000-7000-8000-00000000c001";
export const machine = "0197abcd-0000-7000-8000-00000000c002";
export const [filter, pump] = ["0197abcd-0000-7000-8000-00000000b001", "0197abcd-0000-7000-8000-00000000b002"];
export const keeper = { userId: "0197abcd-0000-7000-8000-000000000501", name: "Sami", employeeId: "MAG-1", checkedBy: "tablet" as const };
export const receiver = "0197abcd-0000-7000-8000-000000000502";
export const pin = "135790";
const offline = vi.fn(() => Promise.reject(new TypeError("Failed to fetch"))) as unknown as typeof fetch;

async function knownReceiver(db: KarryOfflineDb, device: DeviceRecord) {
  const salt = toBase64(new Uint8Array(16).fill(9));
  await db.users.put({ id: receiver, employeeId: "MECA-7", name: "Mourad", pin: { salt, iterations: 1000, verifier: await pinVerifier(device.pinKey, pin, salt, 1000) } });
  await db.unlocks.put({ userId: receiver, lastOnlineAt: new Date(Date.now() - 3_600_000).toISOString(), failures: 0, lockedUntil: null });
}

/** A store tablet with a store of one bin, five filters, one pump by serial number and a work order; it has no network. */
export async function tablet(scanner: QrScanner | null = null): Promise<FormEnvironment> {
  const db = openOfflineDb(`store-home-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  const device: DeviceRecord = {
    id: "this", deviceId: "0197abcd-0000-7000-8000-000000000d01", tenantId: "t1", siteId: site, role: "store", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T05:00:00Z", clockOffsetMs: 0,
  };
  await db.device.put(device);
  await knownReceiver(db, device);
  await db.stores.put(store);
  await db.stockItems.bulkPut([
    { id: filter, code: "FIL-01", name: "Filtre à huile", unit: "pcs", tracking: "none", packs: [] },
    { id: pump, code: "POM-01", name: "Pompe", unit: "pcs", tracking: "serial", packs: [] },
  ]);
  const bin = store.bins[0]?.id ?? "";
  await db.stock.bulkPut([
    { id: "s1", warehouseId: store.id, itemId: filter, quantity: "5", lots: [], serials: [], placed: [{ binId: bin, lot: null, quantity: "5" }] },
    { id: "s2", warehouseId: store.id, itemId: pump, quantity: "1", lots: [], serials: [{ serial: "P-77", binId: bin }], placed: [{ binId: bin, lot: null, quantity: "1" }] },
  ]);
  await db.workOrders.put({ id: order, number: "OT-0007", assetId: machine, assetCode: "PEL-01", type: "corrective", priority: "normal", status: "approved", description: "Changer les filtres", machineStopped: false, tasks: [], plannedFor: [] });
  await db.assets.put({ id: machine, code: "PEL-01", name: "Pelle", type: "excavator", siteId: site, status: "active", make: null, model: null, serialNumber: null, plate: null, labelCode: null, words: ["pel", "01", "pelle"] });
  return { db, device, session: keeper, scanner, camera: null, take: () => Promise.reject(new Error("no camera")), appVersion: "1.4.0", position: () => Promise.resolve(null), send: offline };
}

export async function open(environment: FormEnvironment, language: "fr" | "ar" | "nqo" = "fr") {
  const i18n = await createI18n({ language });
  return { i18n, ...render(<I18nProvider i18n={i18n}><ThemeProvider defaultTheme="outdoor" density="field"><StoreHome environment={environment} lock={vi.fn()} status={null} /></ThemeProvider></I18nProvider>) };
}

export const press = async (name: string | RegExp) => { fireEvent.click(await screen.findByRole("button", { name })); };
export const type = (label: RegExp, value: string) => { fireEvent.change(screen.getByLabelText(label), { target: { value } }); };

export async function chooseBin(code: string) {
  fireEvent.keyDown(screen.getByRole("combobox", { name: /Emplacement/ }), { key: "Enter" });
  fireEvent.click(await screen.findByRole("option", { name: code }));
}
