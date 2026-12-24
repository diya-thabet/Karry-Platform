import { lazy } from "react";

// The camera and the signature pad come in their own chunks (P2.5 decision 8). They are fetched as soon as someone
// unlocks the tablet (online, usually) and again when a form opens; once loaded, a later import needs no network.
const loadCamera = () => import("./PhotoCapture");
const loadPad = () => import("./SignStep");

// The screens of a store tablet and of a weighbridge desk: other tablets never open them, and the first load has a budget.
const loadDesk = () => import("./Desk").then((desk) => ({ default: desk.Desk }));
const loadStore = () => import("./StoreHome").then((store) => ({ default: store.StoreHome }));

export const PhotoCapture = lazy(loadCamera);
export const SignStep = lazy(loadPad);
export const Desk = lazy(loadDesk);
export const StoreHome = lazy(loadStore);

/** Loads both parts ahead of use; a failure here is retried by the form and shown there if it persists. */
export function preloadParts(): void {
  void loadCamera().catch(() => undefined);
  void loadPad().catch(() => undefined);
}
