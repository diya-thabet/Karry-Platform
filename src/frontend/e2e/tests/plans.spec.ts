import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("service plans (P4.6, US-P4-MNT-07)", () => {
  test("the company administrator makes a plan for a machine type and finds it in the list", async ({ page }) => {
    const name = `Plan pelles ${String(Date.now())}`;
    await page.goto(`${portal("demo-carriere-b")}/maintenance/plans/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("textbox", { name: /^Nom$/ }).first().fill(name);
    await page.getByRole("combobox", { name: /^Type de machine/ }).click();
    await page.getByRole("option").first().click();
    await page.getByRole("textbox", { name: /^Nom de la tâche/ }).fill("Vidange 250 h");
    await page.getByRole("textbox", { name: /^Tous les/ }).fill("250");
    await page.getByRole("textbox", { name: /^Liste de contrôle/ }).fill("Changer l’huile");
    await page.getByRole("button", { name: "Enregistrer" }).click();

    await expect(page.getByRole("heading", { level: 1, name: "Plans d’entretien" })).toBeVisible();
    await expect(page.getByRole("link", { name })).toBeVisible();
  });
});
