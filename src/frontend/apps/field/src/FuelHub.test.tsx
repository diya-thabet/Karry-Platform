import "fake-indexeddb/auto";
import { fireEvent, render, screen } from "@testing-library/react";
import axe from "axe-core";
import { generateDeviceKey, importPinKey, pinVerifier, publicJwk, toBase64 } from "@karry/crypto";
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

  await seedRefuel(db, device);
  return { db, device };
}

const receiverId = "0192f0c1-0000-7000-8000-000000000502";
const receiverPin = "135790";

/** A machine with a 400 L tank and an hour meter, and a receiver the tablet knows (unlocked online an hour ago). */
async function seedRefuel(db: KarryOfflineDb, device: DeviceRecord) {
  await db.assets.put({
    id: "0192f0c1-0000-7000-8000-000000000a01", code: "PE-01", name: "Pelle", type: "excavator", siteId: site, status: "active", make: null, model: null, serialNumber: null,
    plate: null, labelCode: null, fuelTankLitres: 400, words: ["pe", "01", "pelle"],
  });
  await db.meters.put({ id: "0192f0c1-0000-7000-8000-000000000b01", assetId: "0192f0c1-0000-7000-8000-000000000a01", kind: "hours", unit: "h", status: "ok" });
  const salt = toBase64(new Uint8Array(16).fill(9));
  await db.users.put({ id: receiverId, employeeId: "CONDUCTEUR-7", name: "Conducteur", pin: { salt, iterations: 1000, verifier: await pinVerifier(device.pinKey, receiverPin, salt, 1000) } });
  await db.unlocks.put({ userId: receiverId, lastOnlineAt: new Date(Date.now() - 3_600_000).toISOString(), failures: 0, lockedUntil: null });
}

/** Every photo of a form is its own: the first is `aaaa…`, the next `bbbb…`, as the camera would give distinct frames. */
let taken = 0;
function nextPhoto(): Photo {
  taken += 1;
  return { ...photo, content: new Uint8Array(32).fill(taken), thumbnail: new Uint8Array([taken]), capture: { ...photo.capture, sha256: "abcdef0123456789"[(taken - 1) % 16]?.repeat(64) ?? "a".repeat(64) } };
}

const offline = vi.fn(() => Promise.reject(new TypeError("Failed to fetch"))) as unknown as typeof fetch;

async function open(db: KarryOfflineDb, device: DeviceRecord, language: "fr" | "en" | "ar" | "emk" | "nqo" = "fr") {
  const camera: Camera = { start: () => Promise.resolve({ stop: () => undefined, focus: () => Promise.resolve() }) };
  const environment: FormEnvironment = {
    db, device, session: attendant, scanner: null, camera, take: () => Promise.resolve(nextPhoto()), appVersion: "1.4.0",
    position: () => Promise.resolve(null), now: () => new Date("2026-12-09T07:15:30Z"), send: offline,
  };
  taken = 0;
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

  it("TC-P3-FUEL-021: offline, a dip is typed with a comma, estimated from the table, photographed and signed into the outbox", async () => {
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
  it("TC-P3-FUEL-022: offline, the note and both dips are typed, compared, photographed and signed into the outbox", async () => {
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


async function chooseRefuel(i18n: { t: (key: string) => string }) {
  fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
  fireEvent.click(await screen.findByRole("button", { name: "Ravitailler une machine" }));
  fireEvent.change(await screen.findByLabelText("Code, nom ou étiquette"), { target: { value: "PE-01" } });
  // The finder drops a choice made on an earlier lookup when the typed one lands: choose again until the choice stays.
  await vi.waitFor(() => {
    const result = screen.queryByRole("button", { name: /PE-01/ });
    if (result) {
      fireEvent.click(result);
    }

    expect(screen.getByRole("button", { name: "Choisir cette machine" })).toBeInTheDocument();
  }, { timeout: 20_000 });
  fireEvent.click(screen.getByRole("button", { name: "Choisir cette machine" }));
  await screen.findByLabelText(new RegExp(i18n.t("field.fuel.dispense.litres")), {}, { timeout: 20_000 });
}

async function fillRefuel() {
  typeDelivery({ "Litres distribués": "120,25", "pompe avant": "5 000", "pompe après": "5120,25", "Compteur de la machine \\(h\\)": "1234,5" });
  await photograph("Photographier le totalisateur avant", "Photo du totalisateur avant prise");
  await photograph("Photographier le totalisateur après", "Photo du totalisateur après prise");
}

describe("a refuel signed by two people on the tablet (US-P3-FUEL-03, ADR-0052)", () => {
  it("TC-P3-FUEL-011: offline, the attendant signs, the receiver unlocks with their own PIN, and one command carries both signatures", async () => {
    const { db, device } = await tablet();
    const { onDone, i18n } = await open(db, device);

    await chooseRefuel(i18n);
    expect(screen.getByRole("button", { name: "Vérifier et passer au receveur" })).toBeDisabled();
    await fillRefuel();
    fireEvent.click(screen.getByRole("button", { name: "Vérifier et passer au receveur" }));
    fireEvent.click(await screen.findByRole("button", { name: "Je signe, je passe au receveur" }));
    expect(await screen.findByRole("heading", { name: "Signature du receveur" })).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(new RegExp(i18n.t("field.unlock.employeeId"))), { target: { value: "CONDUCTEUR-7" } });
    fireEvent.change(screen.getByLabelText(new RegExp(i18n.t("field.unlock.pin"))), { target: { value: receiverPin } });
    fireEvent.click(screen.getByRole("button", { name: "Signer comme receveur" }));

    await vi.waitFor(() => { expect(onDone).toHaveBeenCalledWith("dispense"); });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe("fuel.dispense.record.v1");
    expect(command?.payload).toMatchObject({
      record: { storageId: storage, litres: 120.25, totalizerBefore: 5000, totalizerAfter: 5120.25, meterReading: 1234.5 },
      envelope: { recordType: "fuel.dispense", signer: { userId: attendant.userId, role: "attendant" } },
      coSignature: { envelope: { recordType: "fuel.dispense", signer: { userId: receiverId, role: "receiver" } } },
    });
  }, 30_000);

  it("refuses the attendant as receiver and a wrong PIN, and keeps nothing", async () => {
    const { db, device } = await tablet();
    const { onDone, i18n } = await open(db, device);

    await chooseRefuel(i18n);
    await fillRefuel();
    fireEvent.click(screen.getByRole("button", { name: "Vérifier et passer au receveur" }));
    fireEvent.click(await screen.findByRole("button", { name: "Je signe, je passe au receveur" }));
    fireEvent.change(await screen.findByLabelText(new RegExp(i18n.t("field.unlock.employeeId"))), { target: { value: "pompe-1" } });
    fireEvent.change(screen.getByLabelText(new RegExp(i18n.t("field.unlock.pin"))), { target: { value: "000000" } });
    fireEvent.click(screen.getByRole("button", { name: "Signer comme receveur" }));
    expect(await screen.findByRole("alert", {}, { timeout: 20_000 })).toHaveTextContent("Le receveur doit être une autre personne que le pompiste.");

    fireEvent.change(screen.getByLabelText(new RegExp(i18n.t("field.unlock.employeeId"))), { target: { value: "CONDUCTEUR-7" } });
    fireEvent.change(screen.getByLabelText(new RegExp(i18n.t("field.unlock.pin"))), { target: { value: "000000" } });
    fireEvent.click(screen.getByRole("button", { name: "Signer comme receveur" }));
    await vi.waitFor(() => { expect(screen.getByRole("alert")).toHaveTextContent(i18n.t("field.unlock.failure.wrong")); }, { timeout: 20_000 });
    expect(onDone).not.toHaveBeenCalled();
    expect(await db.outbox.count()).toBe(0);
  }, 30_000);

  it("says before signing when the litres are more than the machine's tank takes, or the readings do not add up", async () => {
    const { db, device } = await tablet();
    const { i18n } = await open(db, device);

    await chooseRefuel(i18n);
    typeDelivery({ "Litres distribués": "500", "pompe avant": "5000", "pompe après": "5120" });

    expect(await screen.findByText(/plus que le réservoir de la machine \(400 L\)/)).toBeInTheDocument();
    expect(screen.getByText(/diffèrent de 120 L, ce qui n’est pas les litres saisis/)).toBeInTheDocument();
  }, 30_000);

  it("shows the machine's last refuel, its last meter reading from the shifts and its tank before anything is typed", async () => {
    const { db, device } = await tablet();
    const machine = "0192f0c1-0000-7000-8000-000000000a01";
    const meter = "0192f0c1-0000-7000-8000-000000000b01";
    await db.lastRefuels.put({ id: machine, at: "2026-12-08T09:30:00Z", litres: "150.5", meterId: meter, meterReading: "1200" });
    await db.meterStates.put({ id: meter, lastEnd: { entryId: "e1", value: "1210.5", at: "2026-12-08T16:00:00Z" }, open: null });
    const { i18n } = await open(db, device);

    await chooseRefuel(i18n);

    expect(await screen.findByText(/Dernier ravitaillement : 150,5 L, le 08\/12\/26/)).toBeInTheDocument();
    expect(screen.getByText(/Dernier relevé du compteur : 1\s210,5 h/)).toBeInTheDocument();
    expect(screen.getByText("Réservoir de la machine : 400 L")).toBeInTheDocument();
  }, 30_000);

  it("says so when the tablet knows no earlier refuel and no reading", async () => {
    const { db, device } = await tablet();
    const { i18n } = await open(db, device);

    await chooseRefuel(i18n);

    expect(await screen.findByText("Aucun ravitaillement antérieur de cette machine sur cette tablette.")).toBeInTheDocument();
    expect(screen.getByText("Aucun relevé de ce compteur sur cette tablette.")).toBeInTheDocument();
  }, 30_000);

  it("offers no meter field for a machine without a meter", async () => {
    const { db, device } = await tablet();
    await db.meters.clear();
    const { i18n } = await open(db, device);

    await chooseRefuel(i18n);
    expect(screen.queryByLabelText(/Compteur de la machine/)).not.toBeInTheDocument();
  }, 30_000);
});

describe("the refuel screens", () => {
  it("have no serious accessibility violation, in the form and in the receiver's step", async () => {
    const { db, device } = await tablet();
    const { i18n } = await open(db, device);
    const serious = async () => (await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations.filter((v) => v.impact === "serious" || v.impact === "critical").map((v) => v.id);

    await chooseRefuel(i18n);
    expect(await serious()).toEqual([]);
    await fillRefuel();
    fireEvent.click(screen.getByRole("button", { name: "Vérifier et passer au receveur" }));
    fireEvent.click(await screen.findByRole("button", { name: "Je signe, je passe au receveur" }));
    await screen.findByRole("heading", { name: "Signature du receveur" });
    expect(await serious()).toEqual([]);
  }, 30_000);
});

describe("fuel for something else (US-P3-FUEL-05)", () => {
  async function chooseOtherUse() {
    fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Carburant pour autre chose" }));
    await screen.findByRole("heading", { name: "Carburant donné à autre chose" });
  }

  async function fillOtherUse() {
    fireEvent.click(screen.getByRole("radio", { name: "Une vente à un tiers" }));
    typeDelivery({ "Nom de qui le reçoit": " Entreprise Ben Ali ", "Litres distribués": "40", "pompe avant": "7000", "pompe après": "7040", Motif: " Dépannage d’un voisin en panne sèche " });
    await photograph("Photographier le totalisateur avant", "Photo du totalisateur avant prise");
    await photograph("Photographier le totalisateur après", "Photo du totalisateur après prise");
  }

  it("TC-P3-FUEL-012: offline, who gets the fuel and why are typed, both photos taken, and one signed command waits for the site manager", async () => {
    const { db, device } = await tablet();
    const { onDone } = await open(db, device);

    await chooseOtherUse();
    expect(screen.getByText(/Un chef de site doit approuver/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Vérifier et signer" })).toBeDisabled();
    await fillOtherUse();
    fireEvent.click(screen.getByRole("button", { name: "Vérifier et signer" }));
    fireEvent.click(await screen.findByRole("button", { name: "Signer" }));

    await vi.waitFor(() => { expect(onDone).toHaveBeenCalledWith("otherUse"); });
    const [command] = await db.outbox.toArray();
    expect(command?.type).toBe("fuel.other_use.record.v1");
    expect(command?.payload).toMatchObject({
      record: { storageId: storage, kind: "sale", counterparty: "Entreprise Ben Ali", litres: 40, reason: "Dépannage d’un voisin en panne sèche", totalizerBefore: 7000, totalizerAfter: 7040 },
      envelope: { recordType: "fuel.other_use", signer: { userId: attendant.userId } },
    });
    expect((command?.payload as { coSignature?: unknown }).coSignature).toBeUndefined();
  }, 30_000);

  it("waits for a kind, a reason of ten characters and both photos, and marks the reason that is too short", async () => {
    const { db, device } = await tablet();
    await open(db, device);

    await chooseOtherUse();
    fireEvent.click(screen.getByRole("radio", { name: "Un groupe électrogène" }));
    typeDelivery({ "Nom de qui le reçoit": "Groupe", "Litres distribués": "40", "pompe avant": "7000", "pompe après": "7040", Motif: "court" });
    expect(await screen.findByText("Cette valeur n’est pas acceptée : vérifiez le chiffre et ses décimales.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Vérifier et signer" })).toBeDisabled();
  }, 30_000);

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation in %s", async (language) => {
    const { db, device } = await tablet();
    const { i18n } = await open(db, device, language);
    fireEvent.click(await screen.findByRole("button", { name: /T-01/ }));
    fireEvent.click(await screen.findByRole("button", { name: i18n.t("field.fuel.action.otherUse") }));
    await screen.findByRole("heading", { level: 1, name: i18n.t("field.fuel.otherUse.title") });

    const result = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
    expect(result.violations.filter((v) => v.impact === "serious" || v.impact === "critical").map((v) => v.id)).toEqual([]);
  }, 30_000);
});
