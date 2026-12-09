import "fake-indexeddb/auto";
import { fireEvent, render, screen } from "@testing-library/react";
import axe from "axe-core";
import { generateDeviceKey, importPinKey, publicJwk } from "@karry/crypto";
import { createI18n, I18nProvider } from "@karry/i18n";
import { openOfflineDb, type DeviceRecord, type KarryOfflineDb } from "@karry/offline";
import type { Camera, Photo } from "./camera";
import { FuelHub } from "./FuelHub";
import type { FormEnvironment } from "./StartShift";

const site = "0192f0c1-0000-7000-8000-000000005001";
const storage = "0192f0c1-0000-7000-8000-00000000f001";
const attendant = { userId: "0192f0c1-0000-7000-8000-000000000501", name: "Karim", employeeId: "POMPE-1", checkedBy: "tablet" as const };

const photo: Photo = {
  content: new Uint8Array(32).fill(5), contentType: "image/webp", thumbnail: new Uint8Array([5]),
  capture: { sha256: "a".repeat(64), capturedAt: "2026-12-09T07:01:00.000Z", deviceId: "d1", appVersion: "1.4.0", width: 1600, height: 1200 },
};

async function tablet(withStorage = true): Promise<{ db: KarryOfflineDb; device: DeviceRecord }> {
  const db = openOfflineDb(`fuel-hub-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  const device: DeviceRecord = {
    id: "this", deviceId: "0192f0c1-0000-7000-8000-000000000d01", tenantId: "t1", siteId: site, privateKey: keys.privateKey, publicKey: await publicJwk(keys.publicKey),
    pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T05:00:00Z", clockOffsetMs: 0,
  };
  await db.device.put(device);
  await db.sites.put({ id: site, code: "NORD", name: "Carrière Nord", type: "quarry", timeZone: "Africa/Tunis" });
  if (withStorage) {
    await db.fuelStorages.put({ id: storage, code: "T-01", kind: "tank", product: "diesel", name: "Cuve principale", capacityLitres: 10000 });
    await db.fuelCalibrations.put({ id: "c1", storageId: storage, number: 1, effectiveFrom: "2026-01-02", points: [["0", "0"], ["100", "1000"]] });
  }

  return { db, device };
}

async function open(db: KarryOfflineDb, device: DeviceRecord, language: "fr" | "en" | "ar" | "emk" | "nqo" = "fr") {
  const camera: Camera = { start: () => Promise.resolve({ stop: () => undefined, focus: () => Promise.resolve() }) };
  const environment: FormEnvironment = {
    db, device, session: attendant, scanner: null, camera, take: () => Promise.resolve(photo), appVersion: "1.4.0",
    position: () => Promise.resolve(null), now: () => new Date("2026-12-09T07:15:30Z"),
  };
  const onDone = vi.fn();
  const onBack = vi.fn();
  const i18n = await createI18n({ language });
  render(<I18nProvider i18n={i18n}><FuelHub environment={environment} onDone={onDone} onBack={onBack} /></I18nProvider>);
  return { onDone, onBack, i18n };
}

async function takeThePhoto() {
  fireEvent.click(screen.getByRole("button", { name: "Photographier la jauge" }));
  fireEvent.loadedData(await screen.findByLabelText("Caméra : cadrez ce qu’il faut photographier"));
  fireEvent.click(await screen.findByRole("button", { name: "Prendre la photo" }));
  fireEvent.click(await screen.findByRole("button", { name: "Garder cette photo" }));
  await screen.findByText("Photo de la jauge prise");
}

async function chooseTheTank() {
  fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
  fireEvent.click(await screen.findByRole("button", { name: "Jauger la cuve" }));
  await screen.findByRole("heading", { name: "Jaugeage" });
}

describe("the fuel entry of the field home (US-P3-FUEL-01)", () => {
  it("says when the tablet keeps no tank yet, and goes back", async () => {
    const { db, device } = await tablet(false);
    const { onBack } = await open(db, device);

    expect(await screen.findByText(/Aucune cuve ni citerne/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Retour" }));
    expect(onBack).toHaveBeenCalled();
  });

  it("TC-P3-FUEL-013: offline, a dip is typed with a comma, estimated from the table, photographed and signed into the outbox", async () => {
    const { db, device } = await tablet();
    const { onDone } = await open(db, device);

    await chooseTheTank();
    expect(screen.getByText("Karim (POMPE-1)")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Vérifier et signer" })).toBeDisabled();
    fireEvent.change(screen.getByLabelText(/Hauteur de jauge/), { target: { value: "42,5" } });
    expect(await screen.findByText(/Environ 425 L dans la cuve/)).toBeInTheDocument();
    await takeThePhoto();
    fireEvent.click(screen.getByRole("button", { name: "Vérifier et signer" }));
    fireEvent.click(await screen.findByRole("button", { name: "Signer le jaugeage" }));

    await vi.waitFor(() => { expect(onDone).toHaveBeenCalled(); });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe("fuel.dip.record.v1");
    expect(command?.payload).toMatchObject({ record: { storageId: storage, dipMm: 425, photo: `sha256:${"a".repeat(64)}` }, envelope: { recordType: "fuel.dip", signer: { userId: attendant.userId } } });
  });

  it("refuses a dip that is not a measure, and tells a dip off the table without refusing it", async () => {
    const { db, device } = await tablet();
    await open(db, device);

    await chooseTheTank();
    fireEvent.change(screen.getByLabelText(/Hauteur de jauge/), { target: { value: "42,55" } });
    expect(await screen.findByRole("alert")).toHaveTextContent(/Ce n’est pas une hauteur possible/);
    fireEvent.change(screen.getByLabelText(/Hauteur de jauge/), { target: { value: "150" } });
    expect(await screen.findByText(/hors du barème/)).toBeInTheDocument();
  });

  it("tells when no calibration table is on the tablet", async () => {
    const { db, device } = await tablet();
    await db.fuelCalibrations.clear();
    await open(db, device);

    await chooseTheTank();
    fireEvent.change(screen.getByLabelText(/Hauteur de jauge/), { target: { value: "42,5" } });
    expect(await screen.findByText(/Aucun barème/)).toBeInTheDocument();
  });

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("the dip screen has no serious accessibility violation in %s", async (language) => {
    const { db, device } = await tablet();
    const { i18n } = await open(db, device, language);
    fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
    fireEvent.click(await screen.findByRole("button", { name: i18n.t("field.fuel.action.dip") }));
    await screen.findByRole("heading", { level: 1 });

    const result = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
    expect(result.violations.filter((v) => v.impact === "serious" || v.impact === "critical").map((v) => v.id)).toEqual([]);
  });
});

async function chooseDelivery() {
  fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
  fireEvent.click(await screen.findByRole("button", { name: "Recevoir une livraison" }));
  await screen.findByRole("heading", { name: "Livraison de carburant" });
}

async function photograph(button: string, done: string) {
  fireEvent.click(screen.getByRole("button", { name: button }));
  fireEvent.loadedData(await screen.findByLabelText("Caméra : cadrez ce qu’il faut photographier"));
  fireEvent.click(await screen.findByRole("button", { name: "Prendre la photo" }));
  fireEvent.click(await screen.findByRole("button", { name: "Garder cette photo" }));
  await screen.findByText(done);
}

function typeDelivery(values: Record<string, string>) {
  for (const [label, value] of Object.entries(values)) {
    fireEvent.change(screen.getByLabelText(new RegExp(label)), { target: { value } });
  }
}

describe("a delivery on the tablet (US-P3-FUEL-02)", () => {
  it("TC-P3-FUEL-014: offline, the note and both dips are typed, compared, photographed and signed into the outbox", async () => {
    const { db, device } = await tablet();
    const { onDone } = await open(db, device);

    await chooseDelivery();
    expect(screen.getByRole("button", { name: "Vérifier et signer" })).toBeDisabled();
    typeDelivery({ Fournisseur: " Agil ", "Numéro du bon": "BL-2041", "Litres commandés": "5 000", "Litres livrés": "4 800,5", "avant la livraison": "10", "après la livraison": "57,9" });
    await photograph("Photographier le bon de livraison", "Photo du bon prise");
    expect(await screen.findByText(/Les jauges disent 479 L entrés ; le bon dit 4 800,5 L/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Vérifier et signer" }));
    fireEvent.click(await screen.findByRole("button", { name: "Signer la livraison" }));

    await vi.waitFor(() => { expect(onDone).toHaveBeenCalledWith("delivery"); });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe("fuel.delivery.record.v1");
    expect(command?.payload).toMatchObject({
      record: { storageId: storage, supplier: "Agil", noteNumber: "BL-2041", orderedLitres: 5000, deliveredLitres: 4800.5, dipBeforeMm: 100, dipAfterMm: 579 },
      envelope: { recordType: "fuel.delivery" },
    });
  });

  it("marks a figure the record cannot take, and waits for the note photo", async () => {
    const { db, device } = await tablet();
    await open(db, device);

    await chooseDelivery();
    typeDelivery({ Fournisseur: "Agil", "Numéro du bon": "7", "Litres commandés": "0", "Litres livrés": "0,5", "avant la livraison": "10", "après la livraison": "57,9" });
    expect(await screen.findByText("Cette valeur n’est pas acceptée : vérifiez le chiffre et ses décimales.")).toBeInTheDocument();
    typeDelivery({ "Litres livrés": "1" });
    expect(screen.getByRole("button", { name: "Vérifier et signer" }), "no note photo yet").toBeDisabled();
  });
});

describe("the delivery screen in every language", () => {
  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation in %s", async (language) => {
    const { db, device } = await tablet();
    const { i18n } = await open(db, device, language);
    fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
    fireEvent.click(await screen.findByRole("button", { name: i18n.t("field.fuel.action.delivery") }));
    await screen.findByRole("heading", { level: 1, name: i18n.t("field.fuel.delivery.title") });

    const result = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
    expect(result.violations.filter((v) => v.impact === "serious" || v.impact === "critical").map((v) => v.id)).toEqual([]);
  });
});
