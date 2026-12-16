import "fake-indexeddb/auto";
import { fireEvent, render, screen } from "@testing-library/react";
import axe from "axe-core";
import { generateDeviceKey, importPinKey, publicJwk } from "@karry/crypto";
import { createI18n, I18nProvider } from "@karry/i18n";
import { openOfflineDb, type DeviceRecord, type KarryOfflineDb, type WorkOrderRow } from "@karry/offline";
import type { Camera, Photo } from "./camera";
import { MaintenanceHub } from "./MaintenanceHub";
import type { FormEnvironment } from "./StartShift";

const site = "0192f0c1-0000-7000-8000-000000005001";
const mechanic = { userId: "0192f0c1-0000-7000-8000-000000000501", name: "Mourad", employeeId: "MECA-1", checkedBy: "tablet" as const };
const machine = "0192f0c1-0000-7000-8000-000000000a01";

const photo: Photo = {
  content: new Uint8Array(32).fill(5), contentType: "image/webp", thumbnail: new Uint8Array([5]),
  capture: { sha256: "a".repeat(64), capturedAt: "2026-12-16T07:01:00.000Z", deviceId: "d1", appVersion: "1.4.0", width: 1600, height: 1200 },
};

const mine: WorkOrderRow = {
  id: "0192f0c1-0000-7000-8000-00000000e001", number: "OT-2026-0001", assetId: machine, assetCode: "PE-01", type: "corrective", priority: "high", status: "scheduled",
  description: "Fuite hydraulique", machineStopped: true, tasks: [{ title: "Remplacer le flexible", done: false }, { title: "Tester", done: false }], plannedFor: [mechanic.userId],
};
const other: WorkOrderRow = { ...mine, id: "0192f0c1-0000-7000-8000-00000000e002", number: "OT-2026-0002", description: "Graissage", tasks: [], plannedFor: [] };

async function tablet(orders: WorkOrderRow[]): Promise<{ db: KarryOfflineDb; device: DeviceRecord }> {
  const db = openOfflineDb(`maintenance-hub-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  const device: DeviceRecord = {
    id: "this", deviceId: "0192f0c1-0000-7000-8000-000000000d01", tenantId: "t1", siteId: site, privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T05:00:00Z", clockOffsetMs: 0,
  };
  await db.device.put(device);
  await db.assets.put({
    id: machine, code: "PE-01", name: "Pelle", type: "excavator", siteId: site, status: "active", make: null, model: null, serialNumber: null, plate: null, labelCode: null, words: ["pe", "01", "pelle"],
  });
  await db.workOrders.bulkPut(orders);
  return { db, device };
}

const offline = vi.fn(() => Promise.reject(new TypeError("Failed to fetch"))) as unknown as typeof fetch;

async function open(db: KarryOfflineDb, device: DeviceRecord) {
  const camera: Camera = { start: () => Promise.resolve({ stop: () => undefined, focus: () => Promise.resolve() }) };
  const environment: FormEnvironment = {
    db, device, session: mechanic, scanner: null, camera, take: () => Promise.resolve(photo), appVersion: "1.4.0",
    position: () => Promise.resolve(null), now: () => new Date("2026-12-16T10:00:00Z"), send: offline,
  };
  const onDone = vi.fn();
  const i18n = await createI18n({ language: "en" });
  const view = render(<I18nProvider i18n={i18n}><MaintenanceHub environment={environment} onDone={onDone} onBack={vi.fn()} /></I18nProvider>);
  return { onDone, view };
}

async function takeThePhoto(button: string) {
  fireEvent.click(screen.getByRole("button", { name: button }));
  fireEvent.loadedData(await screen.findByLabelText(/Camera/));
  fireEvent.click(await screen.findByRole("button", { name: "Take the photo" }));
  fireEvent.click(await screen.findByRole("button", { name: "Keep this photo" }));
}

describe("maintenance on the tablet (US-P4-MNT-08 AC3, US-P4-MNT-09)", () => {
  it("lists the site's work orders offline, the ones planned for this person first", async () => {
    const { db, device } = await tablet([other, mine]);
    const { view } = await open(db, device);

    const buttons = await screen.findAllByRole("button", { name: /OT-2026/ });

    expect(buttons.map((b) => b.textContent)).toEqual([expect.stringContaining("OT-2026-0001"), expect.stringContaining("OT-2026-0002")]);
    expect(buttons[0]).toHaveTextContent("for you");
    expect((await axe.run(view.container)).violations).toEqual([]);
  });

  it("says when the tablet holds no work order yet", async () => {
    const { db, device } = await tablet([]);
    await open(db, device);

    expect(await screen.findByText("No scheduled work on this site yet.")).toBeInTheDocument();
  });

  it("signs a breakdown into the outbox: the machine found offline, what is wrong, stopped, a photo", async () => {
    const { db, device } = await tablet([]);
    const { onDone } = await open(db, device);

    fireEvent.click(await screen.findByRole("button", { name: "Report a breakdown" }));
    fireEvent.change(await screen.findByLabelText(/Machine/), { target: { value: "pel" } });
    fireEvent.click(await screen.findByRole("button", { name: /PE-01/ }));
    fireEvent.change(screen.getByLabelText(/What is wrong/), { target: { value: " Fuite sous la flèche " } });
    await takeThePhoto("Take a photo");
    fireEvent.click(await screen.findByRole("button", { name: "Sign and save" }));

    await vi.waitFor(() => { expect(onDone).toHaveBeenCalledWith("breakdown"); });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe("maintenance.breakdown.report.v1");
    expect(command?.payload).toMatchObject({
      record: { assetId: machine, description: "Fuite sous la flèche", machineStopped: true, photo: `sha256:${"a".repeat(64)}` },
      envelope: { recordType: "maintenance.breakdown", signer: { userId: mechanic.userId, role: "operator" }, evidence: [`sha256:${"a".repeat(64)}`] },
    });
  });

  it("signs a report on a work order: lines done, hours, parts, the signed completion", async () => {
    const { db, device } = await tablet([mine]);
    const { onDone } = await open(db, device);

    fireEvent.click(await screen.findByRole("button", { name: /OT-2026-0001/ }));
    fireEvent.click(await screen.findByRole("checkbox", { name: "Remplacer le flexible" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Tester" }));
    fireEvent.change(screen.getByLabelText("Hours worked"), { target: { value: "2" } });
    fireEvent.change(screen.getByLabelText(/Parts used/), { target: { value: "Flexible x2" } });
    fireEvent.click(screen.getByRole("checkbox", { name: /The work is finished/ }));
    fireEvent.click(screen.getByRole("button", { name: "Sign and save" }));

    await vi.waitFor(() => { expect(onDone).toHaveBeenCalledWith("workReport"); });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe("maintenance.field_report.v1");
    expect(command?.payload).toMatchObject({
      record: { workOrderId: mine.id, doneTasks: [0, 1], parts: [{ name: "Flexible", quantity: 2 }], complete: true },
      envelope: { recordType: "maintenance.field_report", signer: { role: "mechanic" } },
    });
    expect(command?.payload).not.toHaveProperty("envelope.evidence");
  });
});
