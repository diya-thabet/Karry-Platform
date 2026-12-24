import type { Locator, Page } from "@playwright/test";
import { enrolledTablet, enrollmentCode, pin, portal, signIn, unlock } from "./fieldTablet";
import { allSent } from "./fuelTablet";
import { expect, test } from "./guard";
import { receiveFive, receiveNewItem } from "./stockSteps";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

/** A site with one store opens on it: the choice is asked only when other tests have added theirs. */
async function chooseStore(tablet: Page, store: string, next: Locator) {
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
  await chooseStore(tablet, store, tablet.getByRole("heading", { name: "Pour quel ordre de travail ?" }));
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

/** Signs for some of the item that a supplier delivered: the storekeeper on duty, alone, and without a price. */
async function takeIn(tablet: Page, { store, code, quantity, reference }: { store: string; code: string; quantity: string; reference: string }) {
  await tablet.getByRole("button", { name: "Réceptionner des marchandises" }).click();
  await chooseStore(tablet, store, tablet.getByLabel(/Fournisseur/));
  await tablet.getByLabel(/Fournisseur/).fill("Comptoir du Sud");
  await tablet.getByLabel(/Bon de livraison/).fill(reference);
  await tablet.getByRole("button", { name: "Ajouter une pièce" }).click();
  await tablet.getByLabel(/Code, nom ou étiquette/).fill(code);
  await tablet.getByRole("list", { name: "Pièces trouvées" }).getByRole("button", { name: new RegExp(code) }).click();
  await tablet.getByLabel(/Quantité/).fill(quantity);
  await tablet.getByRole("button", { name: "Ajouter à la réception" }).click();
  await tablet.getByRole("button", { name: "Vérifier et signer" }).click();
  await tablet.getByRole("button", { name: "Je signe pour ces marchandises" }).click();
  await expect(tablet.getByText(/Réception signée et gardée/)).toBeVisible();
}

/** The deliveries signed for in the store whose stock the page shows, asked as that page asks. */
async function signedDeliveries(admin: Page) {
  const asked = admin.waitForRequest(/\/api\/v1\/inventory\/warehouses\/[0-9a-f-]{36}/u);
  await admin.reload();
  const request = await asked;
  const store = /^.*\/warehouses\/[0-9a-f-]{36}/u.exec(request.url())?.[0] ?? "";
  const { authorization = "" } = await request.allHeaders();
  const answer = await admin.request.get(`${store}/signed-deliveries`, { headers: { authorization } });
  expect(answer.ok()).toBe(true);
  return ((await answer.json()) as { items: { status: string; reference: string; lines: { quantity: number }[] }[] }).items;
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
    await takeIn(tablet, { store, code, quantity: "7", reference: `BL-T-${stamp}` });

    await context.setOffline(false);
    await allSent(tablet);
    await admin.reload();
    await expect(admin.getByRole("row", { name: new RegExp(code) })).toContainText(/3\s+pièces/u);
    // The goods signed for wait for their prices, once: they are not in the stock of three.
    expect(await signedDeliveries(admin)).toEqual([expect.objectContaining({ status: "open", reference: `BL-T-${stamp}`, lines: [expect.objectContaining({ quantity: 7 })] })]);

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
