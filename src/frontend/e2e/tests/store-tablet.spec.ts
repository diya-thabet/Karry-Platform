import type { Page } from "@playwright/test";
import { enrolledTablet, enrollmentCode, pin, portal, signIn, unlock } from "./fieldTablet";
import { allSent } from "./fuelTablet";
import { expect, test } from "./guard";
import { receiveFive, receiveNewItem } from "./stockSteps";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

/** A site with one store opens on it: the choice is asked only when other tests have added theirs. */
async function chooseStore(tablet: Page, store: string) {
  const next = tablet.getByRole("heading", { name: "Pour quel ordre de travail ?" });
  const choice = tablet.getByRole("button", { name: store });
  await expect(next.or(choice)).toBeVisible();
  if (await choice.isVisible()) {
    await choice.click();
  }

  await expect(next).toBeVisible();
}

/** Hands some of the item over for a machine: the storekeeper on duty signs, then the operator. */
async function handOver(tablet: Page, { store, code, quantity }: { store: string; code: string; quantity: string }) {
  await tablet.getByRole("button", { name: "Remettre des pièces" }).click();
  await chooseStore(tablet, store);
  await tablet.getByRole("button", { name: "Sans ordre de travail : pour une machine" }).click();
  await tablet.getByLabel(/Code, nom ou étiquette/).fill("chg");
  await tablet.getByRole("list", { name: "Machines trouvées" }).getByRole("button", { name: /^CHG-01/u }).click();
  await tablet.getByRole("button", { name: "Choisir cette machine" }).click();
  await tablet.getByLabel(/Motif/).fill("Essai de bout en bout");
  await tablet.getByRole("button", { name: "Ajouter une pièce" }).click();
  await tablet.getByLabel(/Code, nom ou étiquette/).fill(code);
  await tablet.getByRole("list", { name: "Pièces trouvées" }).getByRole("button", { name: new RegExp(code) }).click();
  await tablet.getByLabel(/Quantité/).fill(quantity);
  await tablet.getByRole("button", { name: "Ajouter à la sortie" }).click();
  await tablet.getByRole("button", { name: "Vérifier et signer" }).click();
  await tablet.getByRole("button", { name: "Je signe, je passe au receveur" }).click();
  await tablet.getByLabel(/Matricule/).fill("DEMO-OPERATOR");
  await tablet.getByLabel(/Code PIN/).fill(pin);
  await tablet.getByRole("button", { name: "Signer comme receveur" }).click();
  await expect(tablet.getByText(/Sortie signée par les deux/)).toBeVisible();
}

test.describe("parts handed over on the store tablet (P5.4, US-P5-INV-05 AC1, AC4)", () => {
  // A store and its stock, an enrolment, two unlocks and two syncs: three times the usual minute.
  test.slow();

  test("an issue signed by both people with no network leaves the stock once the network is back, and one for too many waits for the office", async ({ browser, page }) => {
    const stamp = String(Date.now());
    const code = `E2E-T-${stamp}`;
    const store = `Magasin tablette ${stamp}`;
    const office = await browser.newContext({ locale: "fr-FR" });
    const admin = await office.newPage();
    await admin.goto(`${portal("demo-carriere-b")}/stock/items/new`);
    await signIn(admin, tenantAdmin);
    await secondFactor(admin, tenantAdmin);
    await receiveNewItem(admin, { stamp, code, store, site: /Kakoulima/ });

    const context = await browser.newContext({ locale: "fr-FR" });
    const tablet = await enrolledTablet(context, await enrollmentCode(page, "Tablette de magasin"));
    await tablet.getByRole("button", { name: "Verrouiller" }).click();
    await unlock(tablet, "DEMO-STOREKEEPER");
    await expect(tablet.getByRole("button", { name: "Remettre des pièces" })).toBeVisible();
    await context.setOffline(true);

    await handOver(tablet, { store, code, quantity: "2" });

    await context.setOffline(false);
    await allSent(tablet);
    await admin.reload();
    await expect(admin.getByRole("row", { name: new RegExp(code) })).toContainText(/3\s+pièces/u);

    // Four handed over where the stock counts three: nothing is deducted, and the office posts it once more has come in.
    await handOver(tablet, { store, code, quantity: "4" });
    await allSent(tablet);
    await admin.reload();
    await expect(admin.getByRole("link", { name: "Sorties signées à régler (1)" })).toBeVisible();
    await receiveFive(admin, { code, store, reference: `BL-2-${stamp}` });
    await admin.getByRole("link", { name: "Sorties signées à régler (1)" }).click();
    await expect(admin.getByText(/^Non enregistrée : /)).toBeVisible();
    await admin.getByRole("button", { name: "Enregistrer cette sortie" }).click();
    await expect(admin.getByText(/^Enregistrée le /)).toBeVisible();
    await admin.goBack();
    await expect(admin.getByRole("row", { name: new RegExp(code) })).toContainText(/4\s+pièces/u);
    await context.close();
    await office.close();
  });
});
