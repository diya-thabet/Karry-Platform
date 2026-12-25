// The local demo stack: its addresses, and the demo users' password and PIN (`Karry.Host seed-demo`).
export const password = process.env.KARRY_DEMO_PASSWORD ?? "karry-demo-local-only";
export const pin = process.env.KARRY_DEMO_PIN ?? "804613";
export const portal = (slug: string) => `http://${slug}.localhost:5173`;
export const field = (slug: string) => `http://${slug}.localhost:${process.env.KARRY_E2E_FIELD_PORT ?? "5174"}`;
