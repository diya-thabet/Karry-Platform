import { type Browser, type Page } from "@playwright/test";
import { expect, test } from "./guard";
import { enrolledTablet, enrollmentCode, portal, sign, signIn } from "./fieldTablet";
import { secondFactor } from "./totp";

// The weighbridge desk of company B at CAR-KAK (P3.5 slice 9b, ADR-0045), on the demo seed's weighbridge: product
// G-0/31.5 at the site's price, customer CLI-001, trucks RC-2741-B (tare 14 250 kg) and RC-3315-C (tare 12 800 kg).

type Printing = Window & { printed?: string[] };

/** The browser's print dialog replaced by a note of what the print showed: the format, then the ticket's text. */
async function catchPrints(desk: Page) {
  await desk.evaluate(() => {
    const page = window as Printing;
    page.printed = [];
    page.print = () => {
      const sheet = document.querySelector(".ticket-print");
      page.printed?.push(`${sheet?.getAttribute("data-format") ?? "none"}|${sheet?.textContent ?? ""}`);
    };
  });
}

const printed = (desk: Page) => desk.evaluate(() => (window as Printing).printed ?? []);

/** The indicator's photo through the desk's own camera (Chromium's fake camera stream). */
async function photograph(desk: Page) {
  await desk.getByRole("button", { name: "Photographier l’indicateur" }).click();
  await desk.getByRole("button", { name: "Prendre la photo" }).click();
  await desk.getByRole("button", { name: "Garder cette photo" }).click();
  await expect(desk.getByText("Photo de l’indicateur prise")).toBeVisible();
}

/** A truck's first pass: found by part of its plate (Enter takes the first found), sold to `customer`, weighed empty. */
async function firstPass(desk: Page, plate: string, customer: RegExp) {
  await desk.getByLabel(/^Immatriculation/).fill(plate.slice(3, 7));
  await desk.getByLabel(/^Immatriculation/).press("Enter");
  const pass = desk.getByRole("region", { name: "Première pesée" });
  await pass.getByLabel(/^Poids affiché par l’indicateur/).fill("14300");
  await pass.getByRole("combobox", { name: "Client" }).click();
  await desk.getByRole("option", { name: customer }).click();
  await pass.getByRole("combobox", { name: "Produit" }).click();
  await desk.getByRole("option", { name: /^G-0\/31\.5 · / }).click();
  await photograph(desk);
  await pass.getByRole("button", { name: "Enregistrer la première pesée" }).click();
  await expect(desk.getByRole("region", { name: "Camions en première pesée" }).getByRole("button", { name: new RegExp(`^${plate}`, "u") })).toBeVisible();
}

/** The open truck's second pass, loaded: 38 300 kg, so the net is 24 000 kg. */
async function secondPass(desk: Page, plate: string) {
  await desk.getByRole("region", { name: "Camions en première pesée" }).getByRole("button", { name: new RegExp(`^${plate}`, "u") }).click();
  const pass = desk.getByRole("region", { name: "Deuxième pesée" });
  await pass.getByLabel(/^Poids affiché par l’indicateur/).fill("38300");
  await expect(pass.getByText(/^Net 24\s000 kg$/u)).toBeVisible();
  await photograph(desk);
  return pass;
}

const waitForNetwork = "Il attend le réseau : pas de ticket sans son numéro";
const giveProvisional = "Il donne un numéro provisoire, remplacé par le numéro suivant une fois en ligne";

/** Company B's policy for a desk with no number left, set by its administrator in the portal (ADR-0043 §4). */
async function numberingPolicy(browser: Browser, policy: string) {
  const context = await browser.newContext({ locale: "fr-FR" });
  const admin = await context.newPage();
  await admin.goto(`${portal("demo-carriere-b")}/settings/numbering`);
  const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";
  await signIn(admin, tenantAdmin);
  // A privileged role signs in with a second factor (enrolled at its first sign-in).
  await secondFactor(admin, tenantAdmin);
  const form = admin.getByRole("form", { name: "Postes sans numéro" });
  await form.getByRole("combobox", { name: /^Quand un poste n’a plus de numéro/u }).click();
  await admin.getByRole("option", { name: policy }).click();
  const save = form.getByRole("button", { name: "Enregistrer" });
  if (await save.isEnabled()) {
    await save.click();
    await expect(admin.getByText("Numérotation enregistrée").first()).toBeVisible();
  }

  await context.close();
}

test.describe("the weighbridge desk (P3.5, US-P3-WB-01, ADR-0045)", () => {
  test.use({ permissions: ["camera"] });

  test("TC-P3-WB-001 (the desk's side): a truck in and out in two passes, signed by the customer and the weighmaster, printed, and kept by the server", async ({ browser, page }) => {
    test.setTimeout(240_000);
    const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
    const desk = await enrolledTablet(context, await enrollmentCode(page, "Pont-bascule"));
    await expect(desk.getByRole("heading", { level: 1, name: "Poste de pesage" })).toBeVisible();

    await firstPass(desk, "RC-2741-B", /^CLI-001 · /);
    const pass = await secondPass(desk, "RC-2741-B");
    await pass.getByRole("button", { name: "Faire signer le client ou le chauffeur" }).click();
    await sign(desk);
    await expect(pass.getByText("Le client ou le chauffeur a signé.", { exact: false })).toBeVisible();
    await pass.getByRole("button", { name: "Signer le ticket" }).click();

    const notice = desk.getByText(/^Ticket \d+ signé\./u);
    await expect(notice).toBeVisible();
    await catchPrints(desk);
    await desk.getByRole("button", { name: "Imprimer (A5)" }).first().click();
    const [a5] = await printed(desk);
    expect(a5).toMatch(/^a5\|Ticket de pesée/u);
    expect(a5).toContain("RC-2741-B");
    expect(a5).toContain("Signé par le client ou le chauffeur au poste.");

    const recent = desk.getByRole("region", { name: "Tickets signés ici" });
    await expect(recent.getByText("Enregistré par le serveur")).toBeVisible({ timeout: 120_000 });
    await context.close();
  });

  test("a ticket signed offline with the desk's next number reaches the server once the desk is back online", async ({ browser, page }) => {
    test.setTimeout(240_000);
    const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
    const desk = await enrolledTablet(context, await enrollmentCode(page, "Pont-bascule"));

    await firstPass(desk, "RC-3315-C", /^Sans client/u);
    await context.setOffline(true);
    const pass = await secondPass(desk, "RC-3315-C");
    await pass.getByRole("button", { name: "Signer le ticket" }).click();

    await expect(desk.getByText(/^Ticket \d+ signé\./u)).toBeVisible();
    const recent = desk.getByRole("region", { name: "Tickets signés ici" });
    await expect(recent.getByText("À envoyer")).toBeVisible();
    await catchPrints(desk);
    await recent.getByRole("button", { name: "Imprimer (rouleau 80 mm)" }).first().click();
    expect((await printed(desk))[0]).toMatch(/^80mm\|Ticket de pesée/u);

    await context.setOffline(false);
    await expect(recent.getByText("Enregistré par le serveur")).toBeVisible({ timeout: 120_000 });
    await context.close();
  });

  test("TC-P3-WB-006 (the desk's side): a desk with no block signs with a provisional number where the company allows it, and the server keeps the ticket", async ({ browser, page }) => {
    test.setTimeout(300_000);
    await numberingPolicy(browser, giveProvisional);
    try {
      const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
      // The desk never gets a block: every reservation fails, as when the block ran out offline.
      await context.route("**/api/v1/weighbridge/number-blocks", (route) => route.abort());
      const desk = await enrolledTablet(context, await enrollmentCode(page, "Pont-bascule"));

      await firstPass(desk, "RC-2741-B", /^CLI-001 · /u);
      const pass = await secondPass(desk, "RC-2741-B");
      await pass.getByRole("button", { name: "Signer le ticket" }).click();

      await expect(desk.getByText(/^Ticket P-\S+ signé avec un numéro provisoire/u)).toBeVisible();
      const recent = desk.getByRole("region", { name: "Tickets signés ici" });
      await expect(recent.getByText(/^P-\S+ · RC-2741-B · 24\s000 kg$/u)).toBeVisible();
      await expect(recent.getByText("Enregistré par le serveur")).toBeVisible({ timeout: 120_000 });
      await context.close();
    } finally {
      await numberingPolicy(browser, waitForNetwork);
    }
  });
});
