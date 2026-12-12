import type { Browser, Page } from "@playwright/test";
import { expect, test } from "./guard";
import { enrolledTablet, enrollmentCode, pin, portal, unlock } from "./fieldTablet";

/** A litres figure that changes with each run, with a tenth other than zero, so a run finds its own row on a shared database. */
function litresNow(): string {
  const now = Date.now();
  return `${String(20 + (now % 50))},${String(1 + (Math.floor(now / 50) % 9))}`;
}

const tenth = (typed: string, more: number) => (Number(typed.replace(",", ".")) + more).toFixed(1).replace(".", ",");

/**
 * A tablet whose attendant is the demo's fuel attendant, after the demo operator unlocked it once with the network (so
 * the tablet can check their PIN later with none, as the receiver of a refuel).
 */
async function attendantTablet(browser: Browser, page: Page) {
  const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
  const tablet = await enrolledTablet(context, await enrollmentCode(page));
  await tablet.getByRole("button", { name: "Verrouiller" }).click();
  await unlock(tablet, "DEMO-FUEL-ATTENDANT");
  await expect(tablet.getByRole("region", { name: "Synchronisation" }).getByText("À jour", { exact: true })).toBeVisible();
  return { context, tablet };
}

/** The demo tank's actions, on the tablet. */
async function openTank(tablet: Page, action: string) {
  await tablet.getByRole("button", { name: "Carburant" }).click();
  await tablet.getByRole("button", { name: /CUV-01/ }).click();
  await tablet.getByRole("button", { name: action }).click();
}

async function photo(tablet: Page, take: string, taken: string) {
  await tablet.getByRole("button", { name: take }).click();
  await tablet.getByRole("button", { name: "Prendre la photo" }).click();
  await tablet.getByRole("button", { name: "Garder cette photo" }).click();
  await expect(tablet.getByText(taken)).toBeVisible();
}

async function totalizerPhotos(tablet: Page) {
  await photo(tablet, "Photographier le totalisateur avant", "Photo du totalisateur avant prise");
  await photo(tablet, "Photographier le totalisateur après", "Photo du totalisateur après prise");
}

async function chooseLoader(tablet: Page) {
  await tablet.getByLabel(/Code, nom ou étiquette/).fill("chg");
  await tablet.getByRole("list", { name: "Machines trouvées" }).getByRole("button", { name: /^CHG-01/u }).click();
  await tablet.getByRole("button", { name: "Choisir cette machine" }).click();
}

/** Back online, everything the tablet signed goes up; then the demo tank's page in the portal. */
async function syncAndOpenTank(tablet: Page, page: Page) {
  await tablet.context().setOffline(false);
  await expect(tablet.getByRole("region", { name: "Envoi des saisies" }).getByText("Tout est envoyé")).toBeVisible({ timeout: 60_000 });
  await page.goto(`${portal("demo-carriere-b")}/settings/fuel-storages`);
  await page.getByRole("link", { name: /CUV-01/ }).first().click();
}

test.describe("fuel signed offline on the tablet, then synced (P3.9, US-P3-FUEL-02, 03, 05)", () => {
  test.use({ permissions: ["camera"] });
  // An enrolment, two unlocks, photos and a sync each: three times the usual minute.
  test.slow();

  test("TC-P3-FUEL-011: a refuel signed by the attendant and the receiver with no network, shown again as the machine's last refuel", async ({ browser, page }) => {
    const { context, tablet } = await attendantTablet(browser, page);
    await context.setOffline(true);
    const litres = litresNow();

    await openTank(tablet, "Ravitailler une machine");
    await chooseLoader(tablet);
    await tablet.getByLabel(/Litres distribués/).fill(litres);
    await tablet.getByLabel(/Totalisateur de la pompe avant/).fill("5000");
    await tablet.getByLabel(/Totalisateur de la pompe après/).fill(tenth(litres, 5000));
    await totalizerPhotos(tablet);
    await tablet.getByRole("button", { name: "Vérifier et passer au receveur" }).click();
    await tablet.getByRole("button", { name: "Je signe, je passe au receveur" }).click();
    await tablet.getByLabel(/Matricule/).fill("DEMO-OPERATOR");
    await tablet.getByLabel(/Code PIN/).fill(pin);
    await tablet.getByRole("button", { name: "Signer comme receveur" }).click();
    await expect(tablet.getByText(/Ravitaillement signé par les deux/)).toBeVisible();

    // Still offline: the refuel just signed is what the next attendant compares with.
    await openTank(tablet, "Ravitailler une machine");
    await chooseLoader(tablet);
    await expect(tablet.getByText(`Dernier ravitaillement : ${litres} L`, { exact: false })).toBeVisible();
    await tablet.getByRole("button", { name: "Annuler le ravitaillement" }).click();
    // Back from the tank's actions to the list of tanks, then home, where the sending of entries shows.
    await tablet.getByRole("button", { name: "Retour" }).click();
    await tablet.getByRole("button", { name: "Retour" }).click();

    await syncAndOpenTank(tablet, page);
    await expect(page.getByRole("table", { name: "Ravitaillements", exact: true }).getByRole("row").filter({ hasText: litres }).first()).toBeVisible();
    await context.close();
  });

  test("TC-P3-FUEL-022: a delivery with its note and both dips, signed with no network and read in the portal", async ({ browser, page }) => {
    const { context, tablet } = await attendantTablet(browser, page);
    await context.setOffline(true);
    const supplier = `Fournisseur ${String(Date.now())}`;

    await openTank(tablet, "Recevoir une livraison");
    await tablet.getByLabel("Fournisseur", { exact: true }).fill(supplier);
    await tablet.getByLabel("Numéro du bon de livraison").fill("BL-E2E");
    await tablet.getByLabel("Litres commandés").fill("1000");
    await tablet.getByLabel(/Litres livrés/).fill("1000");
    await photo(tablet, "Photographier le bon de livraison", "Photo du bon prise");
    await tablet.getByLabel(/Jauge avant la livraison/).fill("10,0");
    await tablet.getByLabel(/Jauge après la livraison/).fill("20,0");
    await expect(tablet.getByText(/Les jauges disent/)).toBeVisible();
    await tablet.getByRole("button", { name: "Vérifier et signer" }).click();
    await tablet.getByRole("button", { name: "Signer la livraison" }).click();
    await expect(tablet.getByText(/Livraison signée et gardée sur la tablette/)).toBeVisible();

    await syncAndOpenTank(tablet, page);
    await expect(page.getByRole("table", { name: "Livraisons", exact: true }).getByRole("row").filter({ hasText: supplier })).toContainText("BL-E2E");
    await context.close();
  });

  test("TC-P3-FUEL-012: fuel for a generator, signed with no network, waits for the site manager who approves it", async ({ browser, page }) => {
    const { context, tablet } = await attendantTablet(browser, page);
    await context.setOffline(true);
    const who = `Groupe ${String(Date.now())}`;
    const litres = litresNow();

    await openTank(tablet, "Carburant pour autre chose");
    await tablet.getByLabel("Un groupe électrogène").check();
    await tablet.getByLabel(/Nom de qui le reçoit/).fill(who);
    await tablet.getByLabel(/Litres distribués/).fill(litres);
    await tablet.getByLabel(/Totalisateur de la pompe avant/).fill("6000");
    await tablet.getByLabel(/Totalisateur de la pompe après/).fill(tenth(litres, 6000));
    await tablet.getByLabel("Motif").fill("Alimentation du concasseur pendant la coupure");
    await totalizerPhotos(tablet);
    await tablet.getByRole("button", { name: "Vérifier et signer" }).click();
    await tablet.getByRole("button", { name: "Signer", exact: true }).click();
    await expect(tablet.getByText(/puis attend un chef de site/)).toBeVisible();

    // The portal session is the site manager's, who enrolled the tablet: someone else than the signer, signed in just now.
    await syncAndOpenTank(tablet, page);
    const row = page.getByRole("table", { name: "Carburant donné à autre chose", exact: true }).getByRole("row").filter({ hasText: who });
    await row.getByRole("button", { name: "Approuver" }).click();
    await expect(row.getByText("Approuvé")).toBeVisible();
    await context.close();
  });
});
