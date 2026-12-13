import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const manager = "site-manager@demo-carriere-b.karry.test";
const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("the office screens of the pilot (P3.14, US-P3-OPS-02 and 04)", () => {
  test("a person sends a message to support from the help page", async ({ page }) => {
    await page.goto(`${portal("demo-carriere-b")}/help`);
    await signIn(page, manager);

    await page.getByRole("textbox", { name: "Votre message" }).fill(`Essai du formulaire d’aide (${String(Date.now())})`);
    await page.getByRole("button", { name: "Envoyer au support" }).click();

    await expect(page.getByText("Envoyé. Le support répondra à votre adresse e-mail.")).toBeVisible();
    await expect(page.getByRole("textbox", { name: "Votre message" })).toHaveValue("");
  });

  test("the company administrator reads the log of phone messages", async ({ page }) => {
    await page.goto(`${portal("demo-carriere-b")}/settings/messages`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);

    await expect(page.getByRole("heading", { level: 1, name: "Messages téléphone" })).toBeVisible();
    // A new company has sent none; one an earlier run used may have. Either is the page working.
    await expect(page.getByText("Aucun message pour l'instant").or(page.getByRole("table", { name: "Messages téléphone" }))).toBeVisible();
  });

  test("the company administrator asks for a copy of the data, the worker prepares it and it downloads", async ({ page }) => {
    test.slow();
    await page.goto(`${portal("demo-carriere-b")}/settings/export`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);

    await page.getByRole("button", { name: "Préparer une copie" }).click();
    // The toast says it twice: on screen and to a screen reader.
    await expect(page.getByText("La copie est en préparation.").first()).toBeVisible();

    // Newest first: the first row after the header is the copy just asked for.
    const newest = page.getByRole("table", { name: "Télécharger vos données" }).getByRole("row").nth(1);
    await expect(newest).toContainText("Prête", { timeout: 120_000 });
    const downloading = page.waitForEvent("download");
    await newest.getByRole("button").click();

    expect((await downloading).suggestedFilename()).toMatch(/^karry-export-\d{4}-\d{2}-\d{2}\.zip$/);
  });
});
