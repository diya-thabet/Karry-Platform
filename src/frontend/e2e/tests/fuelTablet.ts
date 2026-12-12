import type { Browser, Page } from "@playwright/test";
import { enrolledTablet, enrollmentCode, unlock } from "./fieldTablet";
import { expect } from "./guard";

// Steps of the fuel screens shared by the browser tests (the demo tank CUV-01: 20 000 L, 100 L a centimetre).

/**
 * A tablet whose attendant is the demo's fuel attendant, after the demo operator unlocked it once with the network (so
 * the tablet can check their PIN later with none, as the receiver of a refuel).
 */
export async function attendantTablet(browser: Browser, page: Page) {
  const context = await browser.newContext({ locale: "fr-FR", permissions: ["camera"] });
  const tablet = await enrolledTablet(context, await enrollmentCode(page));
  await tablet.getByRole("button", { name: "Verrouiller" }).click();
  await unlock(tablet, "DEMO-FUEL-ATTENDANT");
  await expect(tablet.getByRole("region", { name: "Synchronisation" }).getByText("À jour", { exact: true })).toBeVisible();
  return { context, tablet };
}

/** The demo tank's actions, on the tablet. */
export async function openTank(tablet: Page, action: string) {
  await tablet.getByRole("button", { name: "Carburant" }).click();
  await tablet.getByRole("button", { name: /CUV-01/ }).click();
  await tablet.getByRole("button", { name: action }).click();
}

export async function fuelPhoto(tablet: Page, take: string, taken: string) {
  await tablet.getByRole("button", { name: take }).click();
  await tablet.getByRole("button", { name: "Prendre la photo" }).click();
  await tablet.getByRole("button", { name: "Garder cette photo" }).click();
  await expect(tablet.getByText(taken)).toBeVisible();
}

/** A delivery typed, photographed and signed: the supplier's note says `litres`, the dips say what went in. */
export async function signDelivery(tablet: Page, note: { supplier: string; litres: string; dipBefore: string; dipAfter: string }) {
  await openTank(tablet, "Recevoir une livraison");
  await tablet.getByLabel("Fournisseur", { exact: true }).fill(note.supplier);
  await tablet.getByLabel("Numéro du bon de livraison").fill("BL-E2E");
  await tablet.getByLabel("Litres commandés").fill(note.litres);
  await tablet.getByLabel(/Litres livrés/).fill(note.litres);
  await fuelPhoto(tablet, "Photographier le bon de livraison", "Photo du bon prise");
  await tablet.getByLabel(/Jauge avant la livraison/).fill(note.dipBefore);
  await tablet.getByLabel(/Jauge après la livraison/).fill(note.dipAfter);
  await expect(tablet.getByText(/Les jauges disent/)).toBeVisible();
  await tablet.getByRole("button", { name: "Vérifier et signer" }).click();
  await tablet.getByRole("button", { name: "Signer la livraison" }).click();
  await expect(tablet.getByText(/Livraison signée et gardée sur la tablette/)).toBeVisible();
}

/** Waits until everything the tablet signed has gone up. */
export async function allSent(tablet: Page) {
  await expect(tablet.getByRole("region", { name: "Envoi des saisies" }).getByText("Tout est envoyé")).toBeVisible({ timeout: 60_000 });
}
