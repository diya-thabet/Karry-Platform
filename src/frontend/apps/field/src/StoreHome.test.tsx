import { cleanup, fireEvent, screen, within } from "@testing-library/react";
import axe from "axe-core";
import type { QrScanner } from "./machines";
import { readDraft, saveDraft } from "./drafts";
import { chooseBin, filter, keeper, machine, open, order, pin, press, pump, receiver, store, tablet, type } from "./storeTabletFixture";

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
    expect(await screen.findByRole("button", { name: /FIL-01.*3 pièces/ })).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: /POM-01.*0 pièces/ })).toBeInTheDocument();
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
    await press("Reprendre la sortie");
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
    await saveDraft(environment.db, { operatorId: keeper.userId, form: "partsIssue" }, draft, new Date());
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
