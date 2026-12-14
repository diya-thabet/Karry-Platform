import "fake-indexeddb/auto";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { generateDeviceKey, importPinKey, publicJwk } from "@karry/crypto";
import { createI18n } from "@karry/i18n";
import { openOfflineDb, plateKey, type DeviceRecord, type TruckRow } from "@karry/offline";
import { App, type FieldEnvironment } from "./App";
import type { Camera, Photo } from "./camera";
import type { Session } from "./unlock";
import { createUpdates } from "./updates";

// The pad is drawn with a finger: in the test a button hands over a signature as the pad would.
vi.mock("./SignStep", () => ({
  default: ({ onConfirm, signer, summary }: { onConfirm: (s: { strokesJson: string; png: Uint8Array }) => Promise<void>; signer: string; summary: string }) => (
    <section aria-label="pad">
      <p>{signer}</p>
      <p>{summary}</p>
      <button type="button" onClick={() => { void onConfirm({ strokesJson: "{\"strokes\":[]}", png: new Uint8Array([137, 80, 78, 71]) }); }}>signer</button>
    </section>
  ),
}));

const weighmasterId = "0197abcd-1234-7000-8000-0000000000e1";
const weighmaster: Session = { userId: weighmasterId, name: "Sami Trabelsi", employeeId: "PB-1", checkedBy: "server" };

const truck = (id: string, plate: string, overrides: Partial<TruckRow> = {}): TruckRow => ({
  id, plate, plateKey: plateKey(plate), status: "active", tareKg: "14250", tareOn: "2026-11-30", maxPayloadKg: "26000", ...overrides,
});

const photo: Photo = {
  content: new Uint8Array([1, 2, 3]), contentType: "image/webp", thumbnail: new Uint8Array([1]),
  capture: { sha256: "a".repeat(64), capturedAt: "2026-12-02T08:00:00.000Z", deviceId: "d1", appVersion: "test", width: 1600, height: 900 },
};
const camera: Camera = { start: () => Promise.resolve({ stop: () => undefined, focus: () => Promise.resolve() }) };

async function desk(role: DeviceRecord["role"]): Promise<FieldEnvironment> {
  const keys = await generateDeviceKey();
  const env = {
    db: openOfflineDb(`desk-${crypto.randomUUID()}`), updates: createUpdates(), persisted: Promise.resolve(true), company: "demo-carriere-a", code: null,
    enroll: vi.fn(), pull: vi.fn(() => Promise.resolve("ok" as const)), unlock: vi.fn(() => Promise.resolve(weighmaster)), scanner: null, camera,
    take: () => Promise.resolve(photo), position: () => Promise.resolve(null), appVersion: "test",
  } as unknown as FieldEnvironment;
  await env.db.device.put({
    id: "this", deviceId: "d1", tenantId: "t1", siteId: "s1", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: 0, ...(role ? { role } : {}),
  });
  await env.db.trucks.bulkPut([truck("t1", "123 TU 4567"), truck("t2", "45 TU 1234", { status: "unverified", tareKg: null, tareOn: null, maxPayloadKg: null })]);
  await env.db.customers.bulkPut([
    { id: "c1", code: "CLI-1", legalName: "Bâtisseurs du Cap", basis: "t", blocked: false, blockedReason: null },
    { id: "c2", code: "CLI-2", legalName: "Routes du Nord", basis: "t", blocked: true, blockedReason: "Impayés" },
  ]);
  await env.db.products.bulkPut([{ id: "p1", code: "G-0/31", name: "Grave 0/31.5", saleUnit: "t", materialId: "m1" }]);
  return env;
}

async function unlocked(env: FieldEnvironment, language: "en" | "fr" = "en") {
  const i18n = await createI18n({ language, pseudo: false });
  render(<App i18n={i18n} environment={env} />);
  const { t } = i18n;
  fireEvent.change(await screen.findByLabelText(t("field.unlock.employeeId"), { exact: false }), { target: { value: "PB-1" } });
  fireEvent.change(screen.getByLabelText(t("field.unlock.pin"), { exact: false }), { target: { value: "804613" } });
  fireEvent.click(screen.getByRole("button", { name: t("field.unlock.submit") }));
  return i18n;
}

/** The element around another, as a test reads it (a notice's buttons beside its text). */
function parentOf(element: HTMLElement): HTMLElement {
  const parent = element.parentElement;
  if (parent === null) {
    throw new Error("no parent element");
  }

  return parent;
}

describe("weighbridge desk shell (P3.5 slice 3, ADR-0045 §1)", () => {
  it("opens the desk on a device enrolled as a desk, with who has it and the tablet's state beside it", async () => {
    await unlocked(await desk("weighbridge"));

    expect(await screen.findByRole("heading", { level: 1, name: "Weighbridge desk" })).toBeInTheDocument();
    expect(screen.getByText("Sami Trabelsi (PB-1)")).toBeInTheDocument();
    expect(screen.getByRole("complementary", { name: "Desk state" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Fuel" })).not.toBeInTheDocument();
    expect(screen.getByLabelText(/^Plate/)).toHaveFocus();
  });

  it.each([undefined, "field"] as const)("keeps the shift screens on a field tablet (role %s)", async (role) => {
    await unlocked(await desk(role));

    expect(await screen.findByRole("button", { name: "Fuel" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Weighbridge desk" })).not.toBeInTheDocument();
  });

  it("finds a truck by any part of its plate, Enter starts the first pass of the first found (US-P3-WB-01)", async () => {
    await unlocked(await desk("weighbridge"));
    const plate = await screen.findByLabelText(/^Plate/);

    fireEvent.change(plate, { target: { value: "45" } });
    const found = await screen.findByRole("list", { name: "Trucks found" });
    expect(within(found).getAllByRole("button").map((b) => b.textContent)).toEqual(["45 TU 1234", "123 TU 4567"]);
    fireEvent.change(plate, { target: { value: "tu-456" } });
    fireEvent.keyDown(plate, { key: "Enter" }); // at once: the answer for "tu-456" may not be shown yet

    expect(await screen.findByRole("heading", { name: "First pass of 123 TU 4567" })).toBeInTheDocument();
    expect(screen.getByLabelText(/^Weight on the indicator/)).toHaveFocus();
  });

  it("shows a chosen truck's tare and payload", async () => {
    await unlocked(await desk("weighbridge"));
    fireEvent.change(await screen.findByLabelText(/^Plate/), { target: { value: "123" } });
    fireEvent.click(await screen.findByRole("button", { name: "123 TU 4567" }));

    const card = await screen.findByRole("region", { name: "Selected truck" });
    expect(within(card).getByText("123 TU 4567")).toBeInTheDocument();
    expect(within(card).getByText(/Registered tare 14,250 kg/)).toBeInTheDocument();
    expect(within(card).getByText("Legal payload 26,000 kg")).toBeInTheDocument();

    const results = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("says when no truck has the plate and flags a truck nobody verified", async () => {
    await unlocked(await desk("weighbridge"), "fr");
    const plate = await screen.findByLabelText(/^Immatriculation/);

    fireEvent.change(plate, { target: { value: "999" } });
    expect(await screen.findByRole("status")).toHaveTextContent("Aucun camion avec cette immatriculation.");
    fireEvent.change(plate, { target: { value: "45 tu" } });
    fireEvent.click(await screen.findByRole("button", { name: "45 TU 1234" }));

    const card = await screen.findByRole("region", { name: "Camion choisi" });
    expect(within(card).getByText("Non vérifié")).toBeInTheDocument();
    expect(within(card).getByText("Pas de tare enregistrée")).toBeInTheDocument();
  });

  it("keeps a first pass with the indicator photo, then lists the truck as open and refuses a second first pass", async () => {
    const env = await desk("weighbridge");
    await unlocked(env);
    fireEvent.change(await screen.findByLabelText(/^Plate/), { target: { value: "123" } });
    fireEvent.click(await screen.findByRole("button", { name: "123 TU 4567" }));
    fireEvent.click(await screen.findByRole("button", { name: "Weigh: first pass" }));
    const pass = await screen.findByRole("region", { name: "First pass" });

    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "14,250" } });
    fireEvent.click(within(pass).getByRole("button", { name: "Keep the first pass" }));
    expect(await within(pass).findByText("Type the weight in whole kilograms, more than 0 and at most 100,000.")).toBeInTheDocument();
    expect(within(pass).getByText("Choose the product.")).toBeInTheDocument();
    expect(within(pass).getByText("A typed weight needs the indicator's photo.")).toBeInTheDocument();

    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "14 250" } });
    fireEvent.click(within(pass).getByRole("combobox", { name: /^Product/ }));
    fireEvent.click(await screen.findByRole("option", { name: "G-0/31 · Grave 0/31.5" }));
    fireEvent.click(within(pass).getByRole("button", { name: "Photograph the indicator" }));
    fireEvent.loadedData(await screen.findByLabelText("Camera: frame what to photograph"));
    fireEvent.click(await screen.findByRole("button", { name: /^Take the photo/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^Keep this photo/ }));
    expect(await within(pass).findByText("Indicator photo taken")).toBeInTheDocument();
    fireEvent.keyDown(within(pass).getByLabelText(/^Weight on the indicator/), { key: "Enter" });

    const open = await screen.findByRole("region", { name: "Trucks on their first pass" });
    expect(await within(open).findByRole("button", { name: /^123 TU 4567\s*14,250 kg/ })).toBeInTheDocument();
    expect(await screen.findByRole("heading", { name: "Second pass of 123 TU 4567" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Weigh: first pass" })).not.toBeInTheDocument();
    const [kept] = await env.db.openTrucks.toArray();
    expect(kept).toMatchObject({ truckId: "t1", direction: "outbound", customerId: null, productId: "p1", weighmasterId, firstPass: { kg: "14250" } });
    // The weighmaster's time on the pass, from the first key in the plate field (slice 10, TC-P3-WB-020).
    expect(kept?.firstPassMs).toEqual(expect.any(Number));
    const keptPhoto = kept?.firstPass.photo as Photo;
    expect([keptPhoto.capture, Array.from(keptPhoto.content)]).toEqual([photo.capture, [1, 2, 3]]);
  });
});

describe("weighbridge desk, second pass (P3.5 slice 5, ADR-0045 §8-§9)", () => {
  async function onSecondPass(customerId: string | null) {
    const env = await desk("weighbridge");
    await env.db.openTrucks.put({
      id: "o1", truckId: "t1", plate: "123 TU 4567", direction: "outbound", customerId, productId: "p1", driver: null,
      firstPass: { kg: "14250", at: "2026-12-02T08:00:00.000Z", photo }, weighmasterId,
    });
    await unlocked(env);
    const open = await screen.findByRole("region", { name: "Trucks on their first pass" });
    fireEvent.click(await within(open).findByRole("button", { name: /^123 TU 4567/ }));
    const pass = await screen.findByRole("region", { name: "Second pass" });
    const weight = within(pass).getByLabelText(/^Weight on the indicator/);
    return { pass, weight, type: (value: string) => { fireEvent.change(weight, { target: { value } }); } };
  }

  it("recalls the first pass, shows the net as typed and warns above the legal payload, never refusing for it", async () => {
    const { pass, weight, type } = await onSecondPass(null);
    expect(within(pass).getByRole("heading", { name: "Second pass of 123 TU 4567" })).toBeInTheDocument();
    expect(within(pass).getByText(/^First pass: 14,250 kg at .*Sale: comes in empty, leaves loaded$/)).toBeInTheDocument();
    expect(weight).toHaveFocus();

    type("38 250");
    expect(within(pass).getByRole("status")).toHaveTextContent("Net 24,000 kg");
    expect(within(pass).queryByRole("alert")).not.toBeInTheDocument();

    type("41250");
    expect(within(pass).getByRole("status")).toHaveTextContent("Net 27,000 kg");
    expect(within(pass).getByText("The net is above the truck's legal payload.")).toBeInTheDocument();
    expect(within(pass).queryByRole("alert")).not.toBeInTheDocument();

    const results = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("says what the server will refuse: a negative net, a weight it does not take", async () => {
    const { pass, type } = await onSecondPass(null);

    type("10000");
    expect(within(pass).getByRole("alert")).toHaveTextContent("The net would be negative: check the direction and the weight.");
    expect(within(pass).queryByRole("status")).not.toBeInTheDocument();

    type("100001");
    expect(within(pass).getByText("Type the weight in whole kilograms, more than 0 and at most 100,000.")).toBeInTheDocument();
  });

  it("refuses a blocked customer until a site manager overrides it with a reason, and flags the ticket (RULE-WB-07)", async () => {
    const { pass, type } = await onSecondPass("c2");
    expect(await within(pass).findByText(/^Routes du Nord is blocked: Impayés\./)).toBeInTheDocument();

    type("38250");
    expect(within(pass).getByRole("alert")).toHaveTextContent("The customer is blocked: a site manager's override with a reason is needed.");
    expect(within(pass).getByText("Blocked customer served")).toBeInTheDocument();

    const override = within(pass).getByRole("group", { name: "Site manager's override" });
    fireEvent.change(within(override).getByLabelText(/^Site manager who allows it/), { target: { value: "Leila Mansour" } });
    fireEvent.change(within(override).getByLabelText(/^Reason/), { target: { value: "  " } });
    expect(within(pass).getByRole("alert")).toBeInTheDocument();
    fireEvent.change(within(override).getByLabelText(/^Reason/), { target: { value: "Paiement reçu ce matin" } });

    expect(within(pass).queryByRole("alert")).not.toBeInTheDocument();
    expect(within(pass).getByText("Blocked customer served")).toBeInTheDocument();
  });
});

describe("weighbridge desk, price preview (P3.5 slice 5c, ADR-0045 §10)", () => {
  async function priced(env: FieldEnvironment, reads: string[]) {
    await env.db.sites.put({ id: "s1", code: "S1", name: "Carrière Nord", type: "quarry", timeZone: "Africa/Tunis" });
    await env.db.fieldAccess.put({ id: weighmasterId, reads });
    await env.db.prices.bulkPut([
      { id: "v1", customerId: null, currency: "TND", effectiveFrom: "2026-01-01", lines: [{ productId: "p1", unitPrice: "30.5" }] },
      { id: "v2", customerId: "c1", currency: "TND", effectiveFrom: "2026-01-01", lines: [{ productId: "p1", unitPrice: "27.5" }] },
    ]);
  }

  async function onSecondPass(customerId: string | null, reads: string[]) {
    const env = await desk("weighbridge");
    await priced(env, reads);
    await env.db.openTrucks.put({
      id: "o1", truckId: "t1", plate: "123 TU 4567", direction: "outbound", customerId, productId: "p1", driver: null,
      firstPass: { kg: "14250", at: "2026-12-02T08:00:00.000Z", photo }, weighmasterId,
    });
    await unlocked(env);
    fireEvent.click(await within(await screen.findByRole("region", { name: "Trucks on their first pass" })).findByRole("button", { name: /^123 TU 4567/ }));
    const pass = await screen.findByRole("region", { name: "Second pass" });
    return { pass, type: (value: string) => { fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value } }); } };
  }

  it("shows the site's price and the amount for the net to a person who reads unit prices", async () => {
    const { pass, type } = await onSecondPass(null, ["sales.prices.unit-price"]);
    const price = await within(pass).findByRole("group", { name: "Price" });
    expect(price).toHaveTextContent("Unit price 30.5 TND/t, from the site's price list");

    type("38250");
    expect(within(price).getByText("Amount 732.000 TND")).toBeInTheDocument();
  });

  it("prices from the customer's own list when it has one", async () => {
    const { pass, type } = await onSecondPass("c1", ["sales.prices.unit-price"]);
    type("37750");

    const price = await within(pass).findByRole("group", { name: "Price" });
    expect(price).toHaveTextContent("Unit price 27.5 TND/t, from the customer's price list");
    expect(within(price).getByText("Amount 646.250 TND")).toBeInTheDocument();
  });

  it("shows no price to a person whose roles do not read unit prices", async () => {
    const { pass, type } = await onSecondPass(null, []);
    type("38250");

    expect(await within(pass).findByRole("status")).toHaveTextContent("Net 24,000 kg");
    expect(within(pass).queryByRole("group", { name: "Price" })).not.toBeInTheDocument();
    expect(within(pass).queryByText(/Unit price|TND/)).not.toBeInTheDocument();
  });
});

describe("weighbridge desk, signing the ticket (P3.5 slice 6b, ADR-0045 §12)", () => {
  async function ready(blocks: { id: string; first: number; last: number; next: number }[], firstPassMs?: number) {
    const env = await desk("weighbridge");
    await env.db.device.update("this", { deviceId: "0197abcd-1234-7000-8000-0000000000d1" });
    await env.db.numbering.put({ id: "this", policy: "online_only", storedTareAllowed: false, blocks, provisionalNext: 1, refreshedAt: "2026-12-03T06:00:00Z" });
    await env.db.openTrucks.put({
      id: "o1", truckId: "t1", plate: "123 TU 4567", direction: "outbound", customerId: null, productId: "p1", driver: null,
      firstPass: { kg: "14250", at: "2026-12-03T07:00:00.000Z", photo }, weighmasterId, ...(firstPassMs === undefined ? {} : { firstPassMs }),
    });
    await unlocked(env);
    fireEvent.click(await within(await screen.findByRole("region", { name: "Trucks on their first pass" })).findByRole("button", { name: /^123 TU 4567/ }));
    const pass = await screen.findByRole("region", { name: "Second pass" });
    const sign = within(pass).getByRole("button", { name: "Sign the ticket" });
    expect(sign).toBeDisabled();
    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "38250" } });
    fireEvent.click(within(pass).getByRole("button", { name: "Photograph the indicator" }));
    fireEvent.loadedData(await screen.findByLabelText("Camera: frame what to photograph"));
    fireEvent.click(await screen.findByRole("button", { name: /^Take the photo/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^Keep this photo/ }));
    await within(pass).findByText("Indicator photo taken");
    return { env, pass, sign };
  }

  it("signs once the weight and its photo are there, then says the number and closes the truck", async () => {
    const { env, sign } = await ready([{ id: "b1", first: 101, last: 150, next: 102 }]);
    expect(sign).toBeEnabled();

    fireEvent.click(sign);

    expect(await screen.findByText("Ticket 102 signed. It leaves as soon as the desk is online.")).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Second pass" })).not.toBeInTheDocument();
    expect(await screen.findByText("No truck is waiting for its second pass.")).toBeInTheDocument();
    const [command] = await env.db.outbox.toArray();
    expect(command?.type).toBe("weighbridge.ticket.issue.v1");
    expect(await env.db.openTrucks.count()).toBe(0);
  });

  it("prints the signed ticket offline on A5 or an 80 mm roll, and lists it with its state (slice 7, §13)", async () => {
    const { env, sign } = await ready([{ id: "b1", first: 101, last: 150, next: 102 }]);
    const printed: (string | null)[] = [];
    const print = vi.spyOn(window, "print").mockImplementation(() => {
      printed.push(document.body.querySelector(".ticket-print")?.getAttribute("data-format") ?? null);
    });

    fireEvent.click(sign);
    const notice = parentOf(await screen.findByText(/^Ticket 102 signed/));
    fireEvent.click(within(notice).getByRole("button", { name: "Print (A5)" }));
    fireEvent.click(within(notice).getByRole("button", { name: "Print (80 mm roll)" }));

    expect(printed).toEqual(["a5", "80mm"]);
    expect(document.body.querySelector(".ticket-print")).toBeNull();
    const recent = await screen.findByRole("region", { name: "Tickets signed here" });
    expect(await within(recent).findByText("102 · 123 TU 4567 · 24,000 kg")).toBeInTheDocument();
    expect(within(recent).getByText("To send")).toBeInTheDocument();
    const [copy] = await env.db.deskTickets.toArray();
    expect(copy).toMatchObject({ number: { number: 102 }, netKg: 24000, weighmaster: "Sami Trabelsi (PB-1)" });
    print.mockRestore();
  });

  it("measures the truck's time at the desk, both passes, and shows the median against 90 s (slice 10, TC-P3-WB-020)", async () => {
    let now = 1_000_000;
    const clock = vi.spyOn(Date, "now").mockImplementation(() => now);
    const { env, sign } = await ready([{ id: "b1", first: 101, last: 150, next: 102 }], 40_000);
    now += 35_400;

    fireEvent.click(sign);

    const recent = await screen.findByRole("region", { name: "Tickets signed here" });
    expect(await within(recent).findByText("75 s at the desk")).toBeInTheDocument();
    const summary = within(recent).getByRole("group", { name: "Time at the desk" });
    expect(within(summary).getByText("Trucks measured: 1 · median 75 s · 1 in 90 s or less")).toBeInTheDocument();
    expect(within(summary).getByText("Online: median 75 s (1)")).toBeInTheDocument();
    expect((await env.db.deskTickets.toArray())[0]?.deskTime).toEqual({ ms: 75_400, online: true });
    clock.mockRestore();
  });

  it("takes the customer's or driver's signature before the weighmaster's, in the record and on the print (slice 8, §14)", async () => {
    const { env, pass, sign } = await ready([{ id: "b1", first: 101, last: 150, next: 102 }]);
    const signature = within(pass).getByRole("region", { name: "Customer or driver signature (optional)" });

    fireEvent.click(within(signature).getByRole("button", { name: "Have the customer or driver sign" }));
    const pad = await within(signature).findByRole("region", { name: "pad" });
    expect(pad).toHaveTextContent("Signed by: the customer or driver");
    expect(pad).toHaveTextContent("Truck 123 TU 4567: net 24,000 kg.");
    fireEvent.click(within(pad).getByRole("button", { name: "signer" }));
    expect(await within(signature).findByText("The customer or driver signed. Their signature goes with the ticket.")).toBeInTheDocument();
    fireEvent.click(sign);

    await screen.findByText(/^Ticket 102 signed/);
    const [command] = await env.db.outbox.toArray();
    const record = (command?.payload as { record: { customerSignature?: string } }).record;
    expect(record.customerSignature).toMatch(/^sha256:[0-9a-f]{64}$/);
    expect((await env.db.deskTickets.toArray())[0]?.customerSigned).toBe(true);
  });

  it("signs without the customer's signature once it is removed", async () => {
    const { env, pass, sign } = await ready([{ id: "b1", first: 101, last: 150, next: 102 }]);
    const signature = within(pass).getByRole("region", { name: "Customer or driver signature (optional)" });
    fireEvent.click(within(signature).getByRole("button", { name: "Have the customer or driver sign" }));
    fireEvent.click(await within(signature).findByRole("button", { name: "signer" }));

    fireEvent.click(await within(signature).findByRole("button", { name: "Remove the signature" }));
    fireEvent.click(sign);

    await screen.findByText(/^Ticket 102 signed/);
    const [command] = await env.db.outbox.toArray();
    expect(command?.payload).not.toHaveProperty("record.customerSignature");
    expect((await env.db.deskTickets.toArray())[0]?.customerSigned).toBe(false);
  });

  it("says why it cannot sign with no number left, and keeps the truck open", async () => {
    const { env, pass, sign } = await ready([]);

    fireEvent.click(sign);

    expect(await within(pass).findByRole("alert")).toHaveTextContent("No ticket number left: connect the desk to the network to get numbers, then sign again.");
    expect([await env.db.outbox.count(), await env.db.openTrucks.count()]).toEqual([0, 1]);
  });
});

describe("weighbridge desk, reversing a ticket (P3.6 slice 3, ADR-0051 §1)", () => {
  async function signedHere(before?: (env: FieldEnvironment) => Promise<unknown>) {
    const env = await desk("weighbridge");
    await env.db.device.update("this", { deviceId: "0197abcd-1234-7000-8000-0000000000d1" });
    await env.db.deskTickets.put({
      id: "0197abcd-0000-7000-8000-00000000f001", commandId: "c-ticket", number: { number: 102 }, plate: "123 TU 4567", direction: "outbound",
      product: "G-0/31 · Grave 0/31.5", customer: null, driver: null, first: { kg: "14250", at: "2026-12-03T07:00:00Z" },
      second: { kg: "38250", at: "2026-12-03T07:30:00Z" }, netKg: 24_000, weighmaster: "Sami Trabelsi (PB-1)", price: null, flags: [],
      signedAt: "2026-12-03T07:30:00Z",
    });
    await before?.(env);
    await unlocked(env);
    return { env, recent: await screen.findByRole("region", { name: "Tickets signed here" }) };
  }

  /** The ticket reversed on this desk, its reversal sent, and the controller's decision as the last pull brought it. */
  const decided = (status: "effective" | "declined", declineReason: string | null = null) => async (env: FieldEnvironment) => {
    const ticket = await env.db.deskTickets.get("0197abcd-0000-7000-8000-00000000f001");
    if (!ticket) {
      throw new Error("The ticket's copy is gone.");
    }

    await env.db.deskTickets.put({ ...ticket, reversal: { id: "r1", commandId: "c-reversal", reason: "Wrong product", signedAt: "2026-12-03T08:00:00Z" } });
    await env.db.reversals.put({ id: "r1", ticketId: "0197abcd-0000-7000-8000-00000000f001", status, declineReason });
  };

  it("asks why, signs the reversal for the weighmaster offline, and lists it with its state", async () => {
    const { env, recent } = await signedHere();

    fireEvent.click(await within(recent).findByRole("button", { name: "Reverse" }));
    const form = within(recent).getByRole("form", { name: "Reverse this ticket" });
    const results = await axe.run(form, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    fireEvent.change(within(form).getByLabelText(/^Why is this ticket wrong\?/), { target: { value: "   " } });
    fireEvent.click(within(form).getByRole("button", { name: "Sign the reversal" }));
    expect(await within(form).findByText("Say why (up to 500 characters).")).toBeInTheDocument();
    fireEvent.change(within(form).getByLabelText(/^Why is this ticket wrong\?/), { target: { value: "Wrong product" } });
    fireEvent.click(within(form).getByRole("button", { name: "Sign the reversal" }));

    expect(await within(recent).findByText("Reversal to send")).toBeInTheDocument();
    expect(within(recent).getByText("Why: Wrong product")).toBeInTheDocument();
    expect(within(recent).queryByRole("button", { name: "Reverse" })).not.toBeInTheDocument();
    const [command] = await env.db.outbox.toArray();
    const payload = command?.payload as { record: { ticketId: string; reason: string }; envelope: { signer: { userId: string } } };
    expect([command?.type, payload.record.ticketId, payload.record.reason, payload.envelope.signer.userId])
      .toEqual(["weighbridge.ticket.reverse.v1", "0197abcd-0000-7000-8000-00000000f001", "Wrong product", weighmasterId]);
  });

  it("offers no reversal for a ticket the server refused, and closes the form unsigned", async () => {
    const { env, recent } = await signedHere();
    fireEvent.click(await within(recent).findByRole("button", { name: "Reverse" }));
    fireEvent.click(within(recent).getByRole("button", { name: "Cancel" }));
    expect(within(recent).queryByRole("form", { name: "Reverse this ticket" })).not.toBeInTheDocument();
    expect(await env.db.outbox.count()).toBe(0);

    const [kept] = await env.db.deskTickets.toArray();
    if (!kept) {
      throw new Error("The ticket's copy is gone.");
    }

    await env.db.deskTickets.put({ ...kept, id: "0197abcd-0000-7000-8000-00000000f002", commandId: "c-refused", signedAt: "2026-12-03T08:00:00Z" });
    await env.db.outbox.put({ commandId: "c-refused", sequence: 1, type: "weighbridge.ticket.issue.v1", payload: {}, signature: "s", status: "rejected", attempts: 1, code: "weighbridge.no_price", flags: [], answeredAt: null, blobs: [] } as never);
    expect(await within(recent).findByText("Refused (weighbridge.no_price)")).toBeInTheDocument();
    expect(within(recent).getAllByRole("button", { name: "Reverse" })).toHaveLength(1);
  });
  it("once a controller countersigns, weighs the corrected ticket of the same truck, naming the original and its reversal (US-P3-WB-02 AC2)", async () => {
    const { env, recent } = await signedHere(decided("effective"));

    expect(await within(recent).findByText("Reversal countersigned: the ticket no longer counts")).toBeInTheDocument();
    fireEvent.click(within(recent).getByRole("button", { name: "Weigh the corrected ticket" }));
    const pass = await screen.findByRole("region", { name: "First pass" });
    expect(within(pass).getByText("Corrected ticket for ticket 102: it replaces the reversed ticket.")).toBeInTheDocument();
    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "14 250" } });
    fireEvent.click(within(pass).getByRole("combobox", { name: /^Product/ }));
    fireEvent.click(await screen.findByRole("option", { name: "G-0/31 · Grave 0/31.5" }));
    fireEvent.click(within(pass).getByRole("button", { name: "Photograph the indicator" }));
    fireEvent.loadedData(await screen.findByLabelText("Camera: frame what to photograph"));
    fireEvent.click(await screen.findByRole("button", { name: /^Take the photo/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^Keep this photo/ }));
    fireEvent.click(await within(pass).findByRole("button", { name: "Keep the first pass" }));

    expect(await screen.findByRole("heading", { name: "Second pass of 123 TU 4567" })).toBeInTheDocument();
    const [open] = await env.db.openTrucks.toArray();
    expect([open?.truckId, open?.corrects]).toEqual(["t1", { ticketId: "0197abcd-0000-7000-8000-00000000f001", reversalId: "r1" }]);
    await waitFor(() => { expect(within(recent).queryByRole("button", { name: "Weigh the corrected ticket" })).not.toBeInTheDocument(); });
  });

  it("shows a declined reversal with the controller's reason, and lets the weighmaster reverse the ticket again", async () => {
    const { env, recent } = await signedHere(decided("declined", "The weights are right"));

    expect(await within(recent).findByText("Reversal declined by a controller: the ticket stands")).toBeInTheDocument();
    expect(within(recent).getByText("Controller's reason: The weights are right")).toBeInTheDocument();
    expect(within(recent).queryByRole("button", { name: "Weigh the corrected ticket" })).not.toBeInTheDocument();
    fireEvent.click(within(recent).getByRole("button", { name: "Reverse" }));
    const form = within(recent).getByRole("form", { name: "Reverse this ticket" });
    fireEvent.change(within(form).getByLabelText(/^Why is this ticket wrong\?/), { target: { value: "Wrong customer" } });
    fireEvent.click(within(form).getByRole("button", { name: "Sign the reversal" }));

    expect(await within(recent).findByText("Reversal to send")).toBeInTheDocument();
    expect((await env.db.deskTickets.get("0197abcd-0000-7000-8000-00000000f001"))?.reversal?.reason).toBe("Wrong customer");
  });
});

describe("weighbridge desk, orders (P3.6 slice 8, ADR-0051 §5)", () => {
  const order = {
    id: "or1", customerId: "c1", productId: "p1", reference: "BC-118", quantity: 30, unit: "t", deliverFrom: "2026-12-01", deliverTo: "2026-12-31", delivered: 10, limit: 33,
  };

  it("offers the chosen customer's open orders on the first pass, and keeps the order with the truck", async () => {
    const env = await desk("weighbridge");
    await env.db.orders.put(order);
    await unlocked(env);
    fireEvent.change(await screen.findByLabelText(/^Plate/), { target: { value: "123" } });
    fireEvent.click(await screen.findByRole("button", { name: "123 TU 4567" }));
    fireEvent.click(await screen.findByRole("button", { name: "Weigh: first pass" }));
    const pass = await screen.findByRole("region", { name: "First pass" });
    expect(within(pass).queryByRole("combobox", { name: /^Order/ })).not.toBeInTheDocument();

    fireEvent.click(within(pass).getByRole("combobox", { name: /^Customer/ }));
    fireEvent.click(await screen.findByRole("option", { name: "CLI-1 · Bâtisseurs du Cap" }));
    fireEvent.click(await within(pass).findByRole("combobox", { name: /^Order/ }));
    fireEvent.click(await screen.findByRole("option", { name: "BC-118 · G-0/31 · 30 t" }));
    expect(within(pass).getByRole("combobox", { name: /^Product/ })).toHaveTextContent("G-0/31 · Grave 0/31.5");
    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "14250" } });
    fireEvent.click(within(pass).getByRole("button", { name: "Photograph the indicator" }));
    fireEvent.loadedData(await screen.findByLabelText("Camera: frame what to photograph"));
    fireEvent.click(await screen.findByRole("button", { name: /^Take the photo/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^Keep this photo/ }));
    fireEvent.click(await within(pass).findByRole("button", { name: "Keep the first pass" }));

    await screen.findByRole("heading", { name: "Second pass of 123 TU 4567" });
    expect((await env.db.openTrucks.toArray())[0]).toMatchObject({ customerId: "c1", productId: "p1", orderId: "or1" });
  });

  it("shows the order's progress, warns past its tolerance without refusing, and signs the order into the record", async () => {
    const env = await desk("weighbridge");
    await env.db.device.update("this", { deviceId: "0197abcd-1234-7000-8000-0000000000d1" });
    await env.db.numbering.put({ id: "this", policy: "online_only", storedTareAllowed: false, blocks: [{ id: "b1", first: 101, last: 150, next: 101 }], provisionalNext: 1, refreshedAt: "2026-12-03T06:00:00Z" });
    await env.db.orders.put(order);
    await env.db.openTrucks.put({
      id: "o1", truckId: "t1", plate: "123 TU 4567", direction: "outbound", customerId: "c1", productId: "p1", driver: null,
      firstPass: { kg: "14250", at: "2026-12-03T07:00:00.000Z", photo }, weighmasterId, orderId: "or1",
    });
    await unlocked(env);
    fireEvent.click(await within(await screen.findByRole("region", { name: "Trucks on their first pass" })).findByRole("button", { name: /^123 TU 4567/ }));
    const pass = await screen.findByRole("region", { name: "Second pass" });
    expect(await within(pass).findByText("Order BC-118: 10.000 of 30.000 t delivered")).toBeInTheDocument();

    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "30250" } });
    expect(within(pass).queryByText(/past its quantity/)).not.toBeInTheDocument();
    fireEvent.change(within(pass).getByLabelText(/^Weight on the indicator/), { target: { value: "38250" } });
    expect(within(pass).getByText(/^This load takes the order past its quantity/)).toBeInTheDocument();
    expect(within(pass).getByText("Past the order")).toBeInTheDocument();
    expect(within(pass).queryByRole("alert")).not.toBeInTheDocument();
    fireEvent.click(within(pass).getByRole("button", { name: "Photograph the indicator" }));
    fireEvent.loadedData(await screen.findByLabelText("Camera: frame what to photograph"));
    fireEvent.click(await screen.findByRole("button", { name: /^Take the photo/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^Keep this photo/ }));
    fireEvent.click(await within(pass).findByRole("button", { name: "Sign the ticket" }));

    expect(await screen.findByText("Ticket 101 signed. It leaves as soon as the desk is online.")).toBeInTheDocument();
    const [command] = await env.db.outbox.toArray();
    expect((command?.payload as { record: { orderId?: string } }).record.orderId).toBe("or1");
    expect((await env.db.deskTickets.toArray())[0]).toMatchObject({ orderId: "or1", flags: ["ORDER_OVER_TOLERANCE"] });
  });
});

describe("weighbridge desk, the daily close (P3.6 slice 9b, ADR-0051 §6)", () => {
  const totals = {
    tickets: 2, reversed: 1, netKg: 34_000,
    products: [{ id: "p1", tickets: 2, netKg: 34_000 }],
    customers: [{ id: null, tickets: 1, netKg: 10_000 }, { id: "c1", tickets: 1, netKg: 24_000 }],
  };
  const day = { day: "2026-12-02", from: "2026-12-02T00:00:00Z", to: "2026-12-03T00:00:00Z", today: "2026-12-03", totals, totalsHash: "sha256:abc", close: null };
  const closed = { ...day, close: { id: "x1", closedAt: "2026-12-03T06:00:00Z", weighmaster: weighmasterId, totals, totalsHash: "sha256:abc" } };

  /** The server as the desk reaches it: the day as `answers` say, one after the other (the last kept), or offline. */
  function server(...answers: unknown[]) {
    const fetch = vi.fn((url: string) => {
      if (!url.startsWith("/api/v1/weighbridge/desk/day?day=")) {
        return Promise.reject(new TypeError("offline"));
      }

      const answer = answers.length > 1 ? answers.shift() : answers[0];
      return answer === undefined ? Promise.reject(new TypeError("offline")) : Promise.resolve(new Response(JSON.stringify(answer), { status: 200 }));
    });
    vi.stubGlobal("fetch", fetch);
    return fetch;
  }

  afterEach(() => { vi.unstubAllGlobals(); });

  async function closing() {
    const env = await desk("weighbridge");
    await env.db.device.update("this", { deviceId: "0197abcd-1234-7000-8000-0000000000d1" });
    await unlocked(env);
    const panel = await screen.findByRole("region", { name: "Daily close" });
    fireEvent.change(within(panel).getByLabelText("Day"), { target: { value: "2026-12-02" } });
    fireEvent.click(within(panel).getByRole("button", { name: "Read the day's totals" }));
    return { env, panel };
  }

  it("reads the day online, shows the server's totals named from the desk's data, signs them and shows the day closed", async () => {
    const fetch = server(day, closed);
    const { env, panel } = await closing();

    expect(await within(panel).findByText("2 tickets, 34,000 kg net")).toBeInTheDocument();
    expect(within(panel).getByText("1 reversed ticket not counted")).toBeInTheDocument();
    expect(await within(panel).findByText("Grave 0/31.5")).toBeInTheDocument();
    expect(within(panel).getByText("Walk-in sales")).toBeInTheDocument();
    expect(within(panel).getByText("Bâtisseurs du Cap")).toBeInTheDocument();
    fireEvent.click(within(panel).getByRole("button", { name: "Sign the close" }));

    expect(await within(panel).findByText("Sending the close…")).toBeInTheDocument();
    const [command] = await env.db.outbox.toArray();
    expect(command).toMatchObject({ type: "weighbridge.day.close.v1" });
    expect((command?.payload as { record: { day: string; totals: unknown; totalsHash: string } }).record).toMatchObject({ day: "2026-12-02", totals, totalsHash: "sha256:abc" });
    await env.db.outbox.update(command?.commandId ?? "", { status: "confirmed" });

    expect(await within(panel).findByText(/^Closed on/)).toBeInTheDocument();
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it("says when the totals changed since they were read, so the weighmaster reads them again", async () => {
    server(day);
    const { env, panel } = await closing();
    fireEvent.click(await within(panel).findByRole("button", { name: "Sign the close" }));
    await waitFor(async () => { expect(await env.db.outbox.count()).toBe(1); });
    const [command] = await env.db.outbox.toArray();

    await env.db.outbox.update(command?.commandId ?? "", { status: "rejected", code: "weighbridge.close_totals_changed" });

    expect(await within(panel).findByRole("alert")).toHaveTextContent("The day's tickets changed since its totals were read");
  });

  it("signs nothing offline: the day's totals are read on the server", async () => {
    server();
    const { env, panel } = await closing();

    expect(await within(panel).findByRole("alert")).toHaveTextContent("connect the desk");
    expect(within(panel).queryByRole("button", { name: "Sign the close" })).toBeNull();
    expect(await env.db.outbox.count()).toBe(0);
  });
});
