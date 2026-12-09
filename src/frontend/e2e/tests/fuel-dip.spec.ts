import { expect, test } from "./guard";
import { enrolledTablet, enrollmentCode, portal } from "./fieldTablet";

test.describe("a dip of the tank, offline then synced (P3.9, US-P3-FUEL-01, TC-P3-FUEL-021)", () => {
  test.use({ permissions: ["camera"] });

  test("TC-P3-FUEL-021: the attendant dips the demo tank with no network, signs it, and once online the site manager reads it on the storage page", async ({ browser, page }) => {
    const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
    const tablet = await enrolledTablet(context, await enrollmentCode(page));
    // The demo tank CUV-01 (20 000 L, 100 L a centimetre) came down with the first synchronisation.
    await context.setOffline(true);

    await tablet.getByRole("button", { name: "Carburant" }).click();
    await tablet.getByRole("button", { name: /CUV-01/ }).click();
    await tablet.getByRole("button", { name: "Jauger la cuve" }).click();
    // A height that changes with each run, with a tenth other than zero (the portal writes 83, not 83,0), among the others on the shared database.
    const now = Date.now();
    const centimetres = 30 + (now % 60) + (1 + (Math.floor(now / 60) % 9)) / 10;
    const typed = centimetres.toFixed(1).replace(".", ",");
    await tablet.getByLabel(/Hauteur de jauge/).fill(typed);
    await expect(tablet.getByText(/Environ .+ L dans la cuve/)).toBeVisible();
    await tablet.getByRole("button", { name: "Photographier la jauge" }).click();
    await tablet.getByRole("button", { name: "Prendre la photo" }).click();
    await tablet.getByRole("button", { name: "Garder cette photo" }).click();
    await expect(tablet.getByText("Photo de la jauge prise")).toBeVisible();
    await tablet.getByRole("button", { name: "Vérifier et signer" }).click();
    await tablet.getByRole("button", { name: "Signer le jaugeage" }).click();
    await expect(tablet.getByText(/Jaugeage signé et gardé sur la tablette/)).toBeVisible();
    await expect(tablet.getByRole("region", { name: "Envoi des saisies" })).toContainText("en attente d’envoi");

    // Back online: the photo, then the signed command, go up once.
    await context.setOffline(false);
    await expect(tablet.getByRole("region", { name: "Envoi des saisies" }).getByText("Tout est envoyé")).toBeVisible({ timeout: 60_000 });

    // The portal: the storage page lists the dip, litres worked out by the server from the table in force.
    await page.goto(`${portal("demo-carriere-b")}/settings/fuel-storages`);
    await page.getByRole("link", { name: /CUV-01/ }).first().click();
    const dips = page.getByRole("table", { name: "Jaugeages" });
    // An earlier run on the same database may have left the same height: the first such row is enough.
    const row = dips.getByRole("row").filter({ hasText: typed }).first();
    await expect(row).toBeVisible();
    const litres = Math.round(centimetres * 100);
    await expect(row).toContainText(new RegExp(String(litres).replace(/\B(?=(\d{3})+(?!\d))/gu, "\\s?"), "u"));
    await context.close();
  });
});
