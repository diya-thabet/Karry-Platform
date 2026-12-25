import { cleanup, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { readDraft, saveDraft } from "./drafts";
import { chooseBin, filter, keeper, open, order, press, pump, store, tablet, type } from "./storeTabletFixture";

const begin = "Réceptionner des marchandises";

async function fillPaper() {
  await press(begin);
  await screen.findByLabelText(/Fournisseur/);
  type(/Fournisseur/, " Comptoir du Sud ");
  type(/Bon de livraison/, "BL-778");
}

async function addFilters(quantity: string) {
  await press("Ajouter une pièce");
  await press(/FIL-01/);
  type(/Quantité/, quantity);
  await chooseBin("A-01");
  await press("Ajouter à la réception");
}

async function sign() {
  await press("Vérifier et signer");
  await press("Je signe pour ces marchandises");
  await screen.findByText(/Réception signée et gardée/, undefined, { timeout: 5000 });
}

describe("goods received on the store tablet (US-P5-INV-04; ADR-0059 §11)", () => {
  it("with no network, are signed for by the storekeeper alone, without a price, and are not added to the stock shown", async () => {
    const environment = await tablet();
    await open(environment);
    await fillPaper();
    expect(screen.getByRole("button", { name: "Vérifier et signer" })).toBeDisabled();
    await addFilters("12");
    await press("Ajouter une pièce");
    await press(/POM-01/);
    type(/Quantité/, "2");
    type(/Numéros de série/, "p-90");
    expect(await screen.findByText(/le bureau la complétera/)).toBeInTheDocument();
    await press("Ajouter à la réception");
    await press("Vérifier et signer");
    const summary = within(await screen.findByRole("region", { name: "Marchandises reçues" }));
    expect(summary.getByText("Comptoir du Sud")).toBeInTheDocument();
    await press("Je signe pour ces marchandises");
    await screen.findByText(/Réception signée et gardée/, undefined, { timeout: 5000 });

    const [command, ...others] = await environment.db.outbox.toArray();
    expect(others).toEqual([]);
    expect(command?.type).toBe("inventory.delivery.record.v1");
    const payload = command?.payload as { record: { deliveryId: string } };
    expect(payload).toMatchObject({ envelope: { recordType: "inventory.delivery", recordId: payload.record.deliveryId, recordVersion: 1, signer: { userId: keeper.userId, role: "storekeeper" } } });
    expect(payload).not.toHaveProperty("coSignature");
    expect(payload.record).toEqual({
      deliveryId: expect.any(String) as string, warehouseId: store.id, supplier: "Comptoir du Sud", reference: "BL-778", at: expect.any(String) as string,
      lines: [{ itemId: filter, quantity: 12, binId: store.bins[0]?.id }, { itemId: pump, quantity: 2, serials: ["P-90"] }],
    });

    // Handing some over: the stock shown is still the five that count, and the tablet says why.
    await press("Remettre des pièces");
    await press(/OT-0007/);
    await press("Ajouter une pièce");
    await press(/FIL-01.*5 pièces/);
    expect(await screen.findByText(/Réceptionné sur cette tablette le/)).toBeInTheDocument();
  });

  it("refuses only what the office could not put right", async () => {
    await open(await tablet());
    await fillPaper();
    await press("Ajouter une pièce");
    await press(/POM-01/);
    type(/Quantité/, "1,5");
    await press("Ajouter à la réception");
    expect(await screen.findByText(/nombre entier de pièces/)).toBeInTheDocument();
    type(/Quantité/, "2");
    type(/Numéros de série/, "p-90\nP-90");
    expect(await screen.findByText(/une seule fois dans cette réception/)).toBeInTheDocument();
    type(/Numéros de série/, "");
    await press("Ajouter à la réception");
    expect(await screen.findByRole("button", { name: "Retirer POM-01" })).toBeInTheDocument();
  });

  it("keeps a delivery and an issue that were both begun, each to be continued", async () => {
    const environment = await tablet();
    const first = await open(environment);
    await fillPaper();
    await addFilters("3");
    await press("Retour à l’accueil");
    await press("Remettre des pièces");
    await press(/OT-0007/);
    await vi.waitFor(async () => { expect(await readDraft(environment.db, keeper.userId, "partsIssue", new Date())).toMatchObject({ target: { id: order } }); });
    first.unmount();

    await open(environment);
    expect(await screen.findByRole("button", { name: "Reprendre la sortie" })).toBeInTheDocument();
    await press("Reprendre la réception");
    expect(await screen.findByDisplayValue("BL-778")).toBeInTheDocument();
    await press("Abandonner cette réception");
    expect(await screen.findByRole("button", { name: begin })).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Reprendre la sortie" })).toBeInTheDocument();
  });

  it("does not offer again a delivery signed just before the tablet stopped", async () => {
    const environment = await tablet();
    await open(environment);
    await fillPaper();
    await addFilters("3");
    const draft = await vi.waitFor(async () => {
      const kept = await readDraft(environment.db, keeper.userId, "goodsReceiving", new Date());
      expect(kept?.lines).toHaveLength(1);
      return kept ?? {};
    });
    await sign();
    await saveDraft(environment.db, { operatorId: keeper.userId, form: "goodsReceiving" }, draft, new Date());
    cleanup();

    await open(environment);
    await press(begin);
    expect(await screen.findByLabelText(/Fournisseur/)).toHaveValue("");
  });

  it("says when the tablet could not keep it", async () => {
    const environment = await tablet();
    await open(environment);
    await fillPaper();
    await addFilters("3");
    await environment.db.device.clear();
    await press("Vérifier et signer");
    await press("Je signe pour ces marchandises");
    expect(await screen.findByText(/n’a pas pu être enregistrée sur la tablette/)).toBeInTheDocument();
  });

  it.each(["fr", "ar", "nqo"] as const)("has no serious accessibility violation in %s", async (language) => {
    const { container, i18n } = await open(await tablet(), language);
    await press(i18n.t("field.store.receive.open"));
    const violations = async () => (await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations.filter((v) => v.impact === "serious" || v.impact === "critical");
    expect(await violations()).toEqual([]);
    await press(i18n.t("field.store.addPart"));
    await press(/POM-01/);
    await screen.findByLabelText(new RegExp(i18n.t("field.store.receive.serials")));
    expect(await violations()).toEqual([]);
  });
});
