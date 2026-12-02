import "fake-indexeddb/auto";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { generateDeviceKey, importPinKey, publicJwk } from "@karry/crypto";
import { createI18n } from "@karry/i18n";
import { openOfflineDb, plateKey, type DeviceRecord, type TruckRow } from "@karry/offline";
import { App, type FieldEnvironment } from "./App";
import type { Session } from "./unlock";
import { createUpdates } from "./updates";

const weighmaster: Session = { userId: "u1", name: "Sami Trabelsi", employeeId: "PB-1", checkedBy: "server" };

const truck = (id: string, plate: string, overrides: Partial<TruckRow> = {}): TruckRow => ({
  id, plate, plateKey: plateKey(plate), status: "active", tareKg: "14250", tareOn: "2026-11-30", maxPayloadKg: "26000", ...overrides,
});

async function desk(role: DeviceRecord["role"]): Promise<FieldEnvironment> {
  const keys = await generateDeviceKey();
  const env = {
    db: openOfflineDb(`desk-${crypto.randomUUID()}`), updates: createUpdates(), persisted: Promise.resolve(true), company: "demo-carriere-a", code: null,
    enroll: vi.fn(), pull: vi.fn(() => Promise.resolve("ok" as const)), unlock: vi.fn(() => Promise.resolve(weighmaster)), scanner: null, camera: null,
    take: vi.fn(), position: () => Promise.resolve(null), appVersion: "test",
  } as unknown as FieldEnvironment;
  await env.db.device.put({
    id: "this", deviceId: "d1", tenantId: "t1", siteId: "s1", privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: 0, ...(role ? { role } : {}),
  });
  await env.db.trucks.bulkPut([truck("t1", "123 TU 4567"), truck("t2", "45 TU 1234", { status: "unverified", tareKg: null, tareOn: null, maxPayloadKg: null })]);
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

describe("weighbridge desk shell (P3.5 slice 3, ADR-0045 §1)", () => {
  it("opens the desk on a device enrolled as a desk, with who has it and the tablet's state beside it", async () => {
    await unlocked(await desk("weighbridge"));

    expect(await screen.findByRole("heading", { level: 1, name: "Weighbridge desk" })).toBeInTheDocument();
    expect(screen.getByText("Sami Trabelsi (PB-1)")).toBeInTheDocument();
    expect(screen.getByRole("complementary", { name: "Desk state" })).toBeInTheDocument();
    expect(screen.queryByRole("navigation")).not.toBeInTheDocument();
    expect(screen.getByLabelText(/^Plate/)).toHaveFocus();
  });

  it.each([undefined, "field"] as const)("keeps the shift screens on a field tablet (role %s)", async (role) => {
    await unlocked(await desk(role));

    expect(await screen.findByRole("navigation")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Weighbridge desk" })).not.toBeInTheDocument();
  });

  it("finds a truck by any part of its plate, Enter takes the first, and shows its tare and payload (US-P3-WB-01)", async () => {
    await unlocked(await desk("weighbridge"));
    const plate = await screen.findByLabelText(/^Plate/);

    fireEvent.change(plate, { target: { value: "45" } });
    const found = await screen.findByRole("list", { name: "Trucks found" });
    expect(within(found).getAllByRole("button").map((b) => b.textContent)).toEqual(["45 TU 1234", "123 TU 4567"]);
    fireEvent.change(plate, { target: { value: "tu-456" } });
    fireEvent.keyDown(plate, { key: "Enter" }); // at once: the answer for "tu-456" may not be shown yet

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
});
