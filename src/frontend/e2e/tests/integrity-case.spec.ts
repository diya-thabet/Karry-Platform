import { portal, signIn } from "./fieldTablet";
import { allSent, attendantTablet, signDelivery } from "./fuelTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const controller = "controller@demo-carriere-b.karry.test";

test.describe("an integrity case, from the alert to its conclusion (P3.12, US-P3-INT-01, TC-P3-INT-001)", () => {
  test.use({ permissions: ["camera"] });
  test.slow();

  test("TC-P3-INT-001: a delivery note that the dips contradict raises an alert; the controller opens a case, takes it, gives it to a colleague and takes it back, writes in it and resolves it", async ({ browser, page }) => {
    // 10 cm to 15 cm is 500 L in the demo tank; the note claims far more, a figure that changes with each run.
    const claimed = String(700 + (Date.now() % 200));
    const { context, tablet } = await attendantTablet(browser, page);
    await signDelivery(tablet, { supplier: `Fournisseur ${claimed}`, litres: claimed, dipBefore: "10,0", dipAfter: "15,0" });
    await allSent(tablet);
    await context.close();

    const office = await (await browser.newContext({ locale: "fr-FR" })).newPage();
    await office.goto(`${portal("demo-carriere-b")}/assets/integrity?rule=RULE-FUEL-01`);
    await signIn(office, controller);
    await secondFactor(office, controller);

    // Newest first: on a database an earlier run used, the first row with this figure is this run's.
    const alert = office.getByRole("row").filter({ hasText: `Le bon indique ${claimed} L` }).first();
    await alert.getByRole("button", { name: "Ouvrir un dossier" }).click();
    await expect(office.getByRole("heading", { name: "Livraison différente des jauges" })).toBeVisible();

    await office.getByRole("button", { name: "Je m’en charge" }).click();
    await expect(office.getByText("Vous vous en occupez")).toBeVisible();

    // Given to a colleague the real roles allow (the list is the server's), then taken back.
    await office.getByRole("combobox", { name: "Confier à" }).click();
    const colleague = office.getByRole("option").first();
    const name = (await colleague.textContent()) ?? "";
    await colleague.click();
    await office.getByRole("button", { name: "Confier le dossier" }).click();
    await expect(office.getByText(`Pris en charge par ${name}`)).toBeVisible();
    await office.getByRole("button", { name: "Je m’en charge" }).click();
    await expect(office.getByText("Vous vous en occupez")).toBeVisible();

    const note = `Bon vérifié avec le fournisseur (${claimed})`;
    await office.getByRole("textbox", { name: "Commentaire" }).fill(note);
    await office.getByRole("button", { name: "Ajouter le commentaire" }).click();
    await expect(office.getByRole("list").getByText(note)).toBeVisible();

    await office.getByRole("textbox", { name: "Ce qui s’est passé" }).fill("Erreur de saisie sur le bon, avoir demandé.");
    await office.getByRole("button", { name: "Résoudre et fermer ses signalements" }).click();
    await expect(office.getByText("Dossier résolu : expliqué").first()).toBeVisible();
    await office.context().close();
  });
});
