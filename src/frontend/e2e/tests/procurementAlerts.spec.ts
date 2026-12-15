import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

/** A moment so many days ago, as a datetime-local field takes it. */
const daysAgo = (days: number) => new Date(Date.now() - days * 86_400_000).toISOString().slice(0, 16);

test.describe("parts to order (P4.4, US-P4-MNT-12)", () => {
  test("a part fitted with little life left is on the list at once, and gets ordered", async ({ page }) => {
    const stamp = String(Date.now());
    const name = `Courroie d’essai ${stamp}`;
    await page.goto(`${portal("demo-carriere-b")}/maintenance/parts/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("textbox", { name: "Nom" }).fill(name);
    await page.getByRole("checkbox", { name: "Pelle" }).check();
    await page.getByRole("textbox", { name: "Durée en jours" }).fill("100");
    await page.getByRole("textbox", { name: /^Délai d’approvisionnement/ }).fill("30");
    await page.getByRole("button", { name: "Ajouter la pièce" }).click();
    await expect(page.getByRole("heading", { level: 1, name })).toBeVisible();

    await page.getByRole("link", { name: "Engins" }).click();
    await page.getByRole("link", { name: "Pelle Komatsu PC350" }).click();
    const panel = page.getByRole("region", { name: "Pièces montées" });
    await panel.getByRole("button", { name: "Monter une pièce" }).click();
    await panel.getByRole("combobox", { name: "Pièce" }).click();
    await page.getByRole("option", { name }).click();
    await panel.getByRole("textbox", { name: "Emplacement" }).fill(`moteur ${stamp}`);
    await panel.getByLabel(/^Montée le/).fill(daysAgo(90));
    await panel.getByRole("button", { name: "Enregistrer la pose" }).click();
    await expect(panel.getByRole("cell", { name: `moteur ${stamp}`, exact: true })).toBeVisible();

    await page.getByRole("link", { name: "Maintenance", exact: true }).click();
    await page.getByRole("link", { name: "Pièces à commander" }).click();
    const row = page.getByRole("row", { name: new RegExp(name) });
    await expect(row).toContainText("En retard");
    await row.getByRole("button", { name: /^Commander/ }).click();
    const dialog = page.getByRole("dialog");
    await dialog.getByRole("textbox", { name: "Référence de commande" }).fill(`BC-${stamp}`);
    await dialog.getByRole("button", { name: "Commander" }).click();
    await expect(row).toContainText(`BC-${stamp}`);
  });
});
