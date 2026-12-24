import "fake-indexeddb/auto";
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { generateDeviceKey, importPinKey, pinVerifier, publicJwk, toBase64 } from "@karry/crypto";
import { createI18n, I18nProvider } from "@karry/i18n";
import { openOfflineDb, type DeviceRecord, type KarryOfflineDb } from "@karry/offline";
import { ThemeProvider } from "@karry/ui";
import type { QrScanner } from "./machines";
import { readDraft, saveDraft } from "./drafts";
import type { FormEnvironment } from "./StartShift";
import { StoreHome } from "./StoreHome";

const site = "0197abcd-0000-7000-8000-000000005001";
const store = { id: "0197abcd-0000-7000-8000-00000000a001", name: "Magasin Nord", kind: "site", bins: [{ id: "0197abcd-0000-7000-8000-00000000f001", code: "A-01", name: null }] };
const order = "0197abcd-0000-7000-8000-00000000c001";
const machine = "0197abcd-0000-7000-8000-00000000c002";
const [filter, pump] = ["0197abcd-0000-7000-8000-00000000b001", "0197abcd-0000-7000-8000-00000000b002"];
const keeper = { userId: "0197abcd-0000-7000-8000-000000000501", name: "Sami", employeeId: "MAG-1", checkedBy: "tablet" as const };
const receiver = "0197abcd-0000-7000-8000-000000000502";
const pin = "135790";
const offline = vi.fn(() => Promise.reject(new TypeError("Failed to fetch"))) as unknown as typeof fetch;

async function knownReceiver(db: KarryOfflineDb, device: DeviceRecord) {
  const salt = toBase64(new Uint8Array(16).fill(9));
  await db.users.put({ id: receiver, employeeId: "MECA-7", name: "Mourad", pin: { salt, iterations: 1000, verifier: await pinVerifier(device.pinKey, pin, salt, 1000) } });
  await db.unlocks.put({ userId: receiver, lastOnlineAt: new Date(Date.now() - 3_600_000).toISOString(), failures: 0, lockedUntil: null });
}

async function tablet(scanner: QrScanner | null = null): Promise<FormEnvironment> {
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
    { id: filter, code: "FIL-01", name: "Filtre à huile", unit: "pièce", tracking: "none", packs: [] },
    { id: pump, code: "POM-01", name: "Pompe", unit: "pièce", tracking: "serial", packs: [] },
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

async function open(environment: FormEnvironment, language: "fr" | "ar" | "nqo" = "fr") {
  const i18n = await createI18n({ language });
  return { i18n, ...render(<I18nProvider i18n={i18n}><ThemeProvider defaultTheme="outdoor" density="field"><StoreHome environment={environment} lock={vi.fn()} status={null} /></ThemeProvider></I18nProvider>) };
}

const press = async (name: string | RegExp) => { fireEvent.click(await screen.findByRole("button", { name })); };
const type = (label: RegExp, value: string) => { fireEvent.change(screen.getByLabelText(label), { target: { value } }); };

async function chooseBin(code: string) {
  fireEvent.keyDown(screen.getByRole("combobox", { name: /Emplacement/ }), { key: "Enter" });
  fireEvent.click(await screen.findByRole("option", { name: code }));
}

async function addFilters(quantity: string) {
  await press("Ajouter une pièce");
  await press(/FIL-01/);
  type(/Quantité/, quantity);
  await chooseBin("A-01");
}

async function bothSign() {
  await press("Vérifier et signer");
  await press("Je signe, je passe au receveur");
  await screen.findByRole("heading", { name: "Signature du receveur" });
  type(/Matricule/, "MECA-7");
  type(/Code PIN/, pin);
  await press("Signer comme receveur");
  await screen.findByText(/Sortie signée par les deux/, undefined, { timeout: 5000 });
}

describe("the store tablet (US-P5-INV-05 AC1, AC4; ADR-0059)", () => {
  it("with no network, parts for a work order are typed, signed by both people and wait in the outbox", async () => {
    const environment = await tablet();
    await open(environment);

    await press("Remettre des pièces");
    await press(/OT-0007/);
    await addFilters("2");
    await press("Ajouter à la sortie");
    await press("Ajouter une pièce");
    await press(/POM-01/);
    fireEvent.click(await screen.findByLabelText("P-77 · A-01"));
    await press("Ajouter à la sortie");
    await bothSign();

    const [command, ...others] = await environment.db.outbox.toArray();
    expect(others).toEqual([]);
    expect(command?.type).toBe("inventory.issue.record.v1");
    const payload = command?.payload as { record: { issueId: string } };
    const binId = store.bins[0]?.id;
    const envelope = (userId: string, role: string) => ({ envelope: { recordType: "inventory.issue", recordId: payload.record.issueId, recordVersion: 1, signer: { userId, role } } });
    expect(payload).toMatchObject({ ...envelope(keeper.userId, "storekeeper"), coSignature: envelope(receiver, "receiver") });
    expect(payload.record).toEqual({
      issueId: expect.any(String) as string, warehouseId: store.id, workOrderId: order, at: expect.any(String) as string,
      lines: [{ itemId: filter, quantity: 2, binId }, { itemId: pump, quantity: 1, serials: ["P-77"], binId }],
    });
    // The parts have left the shelf before anything is sent, and nothing is left to continue.
    await press("Remettre des pièces");
    await press(/OT-0007/);
    await press("Ajouter une pièce");
    expect(await screen.findByRole("button", { name: /FIL-01.*3 pièce/ })).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: /POM-01.*0 pièce/ })).toBeInTheDocument();
  });

  it("without a work order, asks for the machine and why", async () => {
    const environment = await tablet();
    await open(environment);

    await press("Remettre des pièces");
    await press("Sans ordre de travail : pour une machine");
    await press(/PEL-01/);
    await press("Choisir cette machine");
    await addFilters("1");
    await press("Ajouter à la sortie");
    expect(await screen.findByRole("button", { name: "Vérifier et signer" })).toBeDisabled();
    type(/Motif/, "Panne de nuit");
    await bothSign();

    const [command] = await environment.db.outbox.toArray();
    expect(command?.payload).toMatchObject({ record: { assetId: machine, reason: "Panne de nuit" } });
    expect((command?.payload as { record: object }).record).not.toHaveProperty("workOrderId");
  });

  it("warns of more than it counts and lets it be signed; a quantity that is none is refused", async () => {
    await open(await tablet());
    await press("Remettre des pièces");
    await press(/OT-0007/);

    await addFilters("0");
    await press("Ajouter à la sortie");
    expect(await screen.findByText(/Donnez une quantité supérieure à zéro/)).toBeInTheDocument();
    type(/Quantité/, "9");
    expect(await screen.findByText(/n’en compte pas autant ici/)).toBeInTheDocument();
    await press("Ajouter à la sortie");
    expect(await screen.findByRole("button", { name: "Vérifier et signer" })).toBeEnabled();
  });

  it("keeps what was typed when the tablet locks, for the same person only", async () => {
    const environment = await tablet();
    const first = await open(environment);
    await press("Remettre des pièces");
    await press(/OT-0007/);
    await addFilters("2");
    await press("Ajouter à la sortie");
    await screen.findByRole("button", { name: "Retirer FIL-01" });
    await vi.waitFor(async () => { expect((await readDraft<{ lines: unknown[] }>(environment.db, keeper.userId, "partsIssue", new Date()))?.lines).toHaveLength(1); });
    first.unmount();

    const other = await open({ ...environment, session: { ...keeper, userId: "someone-else" } });
    expect(await screen.findByRole("button", { name: "Remettre des pièces" })).toBeInTheDocument();
    expect(screen.queryByText(/n’a pas été signée/)).not.toBeInTheDocument();
    other.unmount();

    await open(environment);
    expect(await screen.findByText(/n’a pas été signée/)).toBeInTheDocument();
    await press("Reprendre");
    expect(await screen.findByRole("button", { name: "Retirer FIL-01" })).toBeInTheDocument();
    await press("Abandonner cette sortie");
    expect(await screen.findByRole("button", { name: "Remettre des pièces" })).toBeInTheDocument();
    expect(await environment.db.drafts.count()).toBe(0);
  });

  it("does not offer again an issue signed just before the tablet stopped", async () => {
    const environment = await tablet();
    await open(environment);
    await press("Remettre des pièces");
    await press(/OT-0007/);
    await addFilters("2");
    await press("Ajouter à la sortie");
    await screen.findByRole("button", { name: "Retirer FIL-01" });
    const draft = await vi.waitFor(async () => {
      const kept = await readDraft(environment.db, keeper.userId, "partsIssue", new Date());
      expect(kept?.lines).toHaveLength(1);
      return kept ?? {};
    });
    await bothSign();
    await saveDraft(environment.db, keeper.userId, "partsIssue", draft, new Date());
    cleanup();

    await open(environment);
    await press("Remettre des pièces");
    expect(await screen.findByRole("heading", { name: "Pour quel ordre de travail ?" })).toBeInTheDocument();
  });

  it("takes a part by its label, and says when it is a machine's", async () => {
    let read: (text: string) => void = () => undefined;
    const scanner: QrScanner = { start: (_video, onCode) => { read = onCode; return Promise.resolve(() => undefined); } };
    await open(await tablet(scanner));
    await press("Remettre des pièces");
    await press(/OT-0007/);
    await press("Ajouter une pièce");
    await press("Scanner l’étiquette QR");
    read(`KRY1:${"A".repeat(26)}`);
    expect(await screen.findByText(/C’est l’étiquette d’une machine/)).toBeInTheDocument();
    await press("Scanner l’étiquette QR");
    read(`KRI1:${pump.replaceAll("-", "").toUpperCase()}`);
    expect(await screen.findByRole("heading", { name: /POM-01/ })).toBeInTheDocument();
  });

  it("asks which store when the site has several, and says when it has none", async () => {
    const environment = await tablet();
    await environment.db.stores.put({ ...store, id: "0197abcd-0000-7000-8000-00000000a002", name: "Atelier", bins: [] });
    const several = await open(environment);
    await press("Remettre des pièces");
    await press("Atelier");
    expect(await screen.findByRole("heading", { name: "Pour quel ordre de travail ?" })).toBeInTheDocument();
    several.unmount();

    const bare = await tablet();
    await bare.db.stores.clear();
    await open(bare);
    await press("Remettre des pièces");
    expect(await screen.findByText(/aucun magasin de son site/)).toBeInTheDocument();
  });

  it.each(["fr", "ar", "nqo"] as const)("has no serious accessibility violation in %s", async (language) => {
    const { container, i18n } = await open(await tablet(), language);
    await press(i18n.t("field.store.issue"));
    await press(/OT-0007/);
    await press(i18n.t("field.store.addPart"));
    await press(/POM-01/);
    await screen.findByLabelText(/P-77/);
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations.filter((v) => v.impact === "serious" || v.impact === "critical")).toEqual([]);
    expect(within(container).getByRole("heading", { level: 1 })).toBeInTheDocument();
  });
});
