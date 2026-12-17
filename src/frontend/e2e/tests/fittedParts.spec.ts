import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("parts on a machine (P4.2, US-P4-MNT-02)", () => {
  test("the company administrator fits a part on the excavator and takes it off again", async ({ page }) => {
    const stamp = String(Date.now());
    const name = `Dent d’essai ${stamp}`;
    const position = `godet ${stamp}`;
    await page.goto(`${portal("demo-carriere-b")}/maintenance/parts/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("textbox", { name: "Nom" }).fill(name);
    await page.getByRole("checkbox", { name: "Pelle" }).check();
    await page.getByRole("textbox", { name: "Durée en heures" }).fill("250");
    await page.getByRole("button", { name: "Ajouter la pièce" }).click();
    await expect(page.getByRole("heading", { level: 1, name })).toBeVisible();

    await page.getByRole("link", { name: "Engins" }).click();
    await page.getByRole("link", { name: "Pelle Komatsu PC350" }).click();
    const panel = page.getByRole("region", { name: "Pièces montées" });
    await panel.getByRole("button", { name: "Monter une pièce" }).click();
    await panel.getByRole("combobox", { name: "Pièce" }).click();
    await page.getByRole("option", { name }).click();
    await panel.getByRole("textbox", { name: "Emplacement" }).fill(position);
    await panel.getByRole("button", { name: "Enregistrer la pose" }).click();
    await expect(panel.getByRole("cell", { name: position, exact: true })).toBeVisible();
    await panel.getByRole("row", { name: position }).getByText("Voir le calcul").click();
    await expect(panel.getByRole("row", { name: position })).toContainText("250");

    // Its wear chart (US-P4-ANA-01): a plot drawn from what the API says the part has used.
    await panel.getByRole("button", { name: `Courbe d’usure de ${name} · ${position}` }).click();
    const chart = page.getByRole("dialog", { name: `${name} · ${position}` });
    await expect(chart.getByRole("img", { name: `Usure de ${name} dans le temps` })).toBeVisible();
    await page.keyboard.press("Escape");

    await panel.getByRole("button", { name: `Déposer ${name} (${position})` }).click();
    await panel.getByRole("button", { name: "Enregistrer la dépose" }).click();
    await expect(panel.getByRole("row", { name: position })).toContainText("Déposée le");
  });
});
