import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("the catalogue of wear parts (P4.1, US-P4-MNT-01)", () => {
  test("the company administrator adds a part, finds it in the list and archives it", async ({ page }) => {
    const name = `Filtre d’essai ${String(Date.now())}`;
    await page.goto(`${portal("demo-carriere-b")}/maintenance/parts/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);

    await page.getByRole("textbox", { name: "Nom" }).fill(name);
    await page.getByRole("checkbox", { name: "Pelle" }).check();
    await page.getByRole("textbox", { name: "Durée en heures" }).fill("250,5");
    await page.getByRole("button", { name: "Ajouter la pièce" }).click();
    await expect(page.getByRole("heading", { level: 1, name })).toBeVisible();

    await page.getByRole("button", { name: "Archiver" }).click();
    await expect(page.getByRole("region", { name: "Fiche de la pièce" })).toContainText("250,5 h");
  });

  test("the overview and the grouped stops open for a company that has maintenance", async ({ page }) => {
    await page.goto(`${portal("demo-carriere-b")}/maintenance/overview`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await expect(page.getByRole("heading", { level: 1, name: "Synthèse maintenance" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Remplacements des 90 prochains jours" })).toBeVisible();

    await page.goto(`${portal("demo-carriere-b")}/maintenance/stops`);
    await expect(page.getByRole("heading", { level: 1, name: "Arrêts groupés" })).toBeVisible();
  });

  test("the library proposes parts in the person's language", async ({ page }) => {
    await page.goto(`${portal("demo-carriere-b")}/maintenance/parts/library`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);

    await expect(page.getByRole("cell", { name: "Mâchoires de concasseur", exact: true })).toBeVisible();
  });
});
