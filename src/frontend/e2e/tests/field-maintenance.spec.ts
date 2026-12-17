import { expect, test } from "./guard";
import { chg01, enrolledTablet, enrollmentCode, portal, unlock } from "./fieldTablet";
import type { Locator, Page } from "@playwright/test";

/** The planned day, as a datetime-local field takes it. */
const tomorrow = new Date(Date.now() + 86_400_000).toISOString().slice(0, 10);

/** The app's own camera (Chromium's fake stream), from the button that opens it to the photo kept. */
async function takePhoto(tablet: Page, opener: Locator) {
  await opener.click();
  await tablet.getByRole("button", { name: "Prendre la photo" }).click();
  await tablet.getByRole("button", { name: "Garder cette photo" }).click();
}

const allSent = async (tablet: Page) => {
  await expect(tablet.getByRole("region", { name: "Envoi des saisies" }).getByText("Tout est envoyé")).toBeVisible({ timeout: 120_000 });
};

/** Signed breakdown of the wheel loader, from the tablet's home. */
async function reportBreakdown(tablet: Page, description: string) {
  await tablet.getByRole("button", { name: "Maintenance", exact: true }).click();
  await tablet.getByRole("button", { name: "Signaler une panne" }).click();
  await tablet.getByLabel("Engin (code ou nom)").fill(chg01.search);
  await tablet.getByRole("button", { name: new RegExp(`^${chg01.code}`, "u") }).click();
  await tablet.getByLabel("Ce qui ne va pas").fill(description);
  await takePhoto(tablet, tablet.getByRole("button", { name: "Prendre une photo" }));
  await tablet.getByRole("button", { name: "Signer et enregistrer" }).click();
  await expect(tablet.getByText("Panne signée. Elle part quand la tablette a du réseau.")).toBeVisible();
}

/** The office approves the reported work and plans it for the demo mechanic. */
async function approveAndPlan(page: Page, description: string) {
  await page.goto(`${portal("demo-carriere-b")}/maintenance/work-orders`);
  await page.getByRole("row", { name: new RegExp(description) }).getByRole("link").first().click();
  await page.getByRole("button", { name: "Approuver" }).click();
  await expect(page.getByText("Approuvé", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Planifier" }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel(/^Début/).fill(`${tomorrow}T08:00`);
  await dialog.getByLabel(/^Fin/).fill(`${tomorrow}T12:00`);
  await dialog.getByRole("checkbox", { name: /Demo Mechanic/ }).check({ timeout: 30_000 });
  await dialog.getByRole("button", { name: "Planifier" }).click();
  await expect(page.getByText("Planifié", { exact: true })).toBeVisible();
}

/** The mechanic takes the tablet over, finds the work planned for them and signs its end. */
async function completeAsMechanic(tablet: Page, description: string) {
  await tablet.getByRole("button", { name: "Maintenance", exact: true }).click();
  const order = tablet.getByRole("button", { name: new RegExp(description) });
  await expect(order).toContainText("pour vous");
  await order.click();
  await tablet.getByLabel("Heures travaillées").fill("1,5");
  await takePhoto(tablet, tablet.getByRole("button", { name: "Photo après le travail" }));
  await tablet.getByRole("checkbox", { name: "Le travail est terminé : signer la fin" }).check();
  await tablet.getByRole("button", { name: "Signer et enregistrer" }).click();
  await expect(tablet.getByText("Rapport signé. Il part quand la tablette a du réseau.")).toBeVisible();
}

test.describe("a breakdown and its repair from the tablet (P4.7, US-P4-MNT-08 AC3, US-P4-MNT-09)", () => {
  test.use({ permissions: ["camera"] });

  test("an operator reports a breakdown offline, the office plans it, and the mechanic completes it offline", async ({ browser, page }) => {
    test.setTimeout(360_000);
    const description = `Flexible arraché ${String(Date.now())}`;
    const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
    const tablet = await enrolledTablet(context, await enrollmentCode(page));

    await context.setOffline(true);
    await reportBreakdown(tablet, description);
    await context.setOffline(false);
    await allSent(tablet);

    await approveAndPlan(page, description);

    // The mechanic signs in while the tablet has the network, pulls the planned work, then loses the network.
    await tablet.getByRole("button", { name: "Verrouiller" }).click();
    await unlock(tablet, "DEMO-MECHANIC");
    await tablet.getByRole("button", { name: "Actualiser" }).click();
    await expect(tablet.getByRole("region", { name: "Synchronisation" }).getByText("À jour", { exact: true })).toBeVisible();
    await context.setOffline(true);
    await completeAsMechanic(tablet, description);
    await context.setOffline(false);
    await allSent(tablet);

    // The office screen does not refresh itself, and the report reaches the server after the tablet says it is sent.
    await expect(async () => {
      await page.reload();
      await expect(page.getByText("Terminé", { exact: true })).toBeVisible({ timeout: 5_000 });
    }).toPass({ timeout: 60_000 });
  });
});
