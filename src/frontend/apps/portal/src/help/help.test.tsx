import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen } from "@testing-library/react";
import { vi } from "vitest";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { rememberReference } from "../app/lastReference";
import { fakeApi } from "../testing/fakeApi";
import { seriousViolations, untranslatedTexts } from "../testing/localization";

async function open(api: ReturnType<typeof fakeApi>, pseudo = false) {
  const i18n = await createI18n({ language: "en", pseudo });
  render(<App i18n={i18n} auth={await signedInAuth()} api={api.client} history={createMemoryHistory({ initialEntries: ["/help"] })} />);
}

async function write(api: ReturnType<typeof fakeApi>, tick = false) {
  await open(api);
  fireEvent.change(await screen.findByLabelText(/Your message/u), { target: { value: "The page stays empty." } });
  if (tick) {
    fireEvent.click(screen.getByRole("checkbox", { name: /about this device/u }));
  }

  fireEvent.click(screen.getByRole("button", { name: "Send to support" }));
  await screen.findByText("Sent. Support will answer at your e-mail address.");
}

const sent = (api: ReturnType<typeof fakeApi>) => api.sent.find((call) => call.path === "/api/v1/tenancy/feedback")?.body as { device: string | null };

describe("help and feedback (US-P3-OPS-02, TC-P3-OPS-004)", () => {
  it("carries the reference of the last error, and nothing about the device unless ticked", async () => {
    rememberReference("trace-last-1");
    const api = fakeApi({ permissions: [] });

    await write(api);

    expect(sent(api)).toMatchObject({ message: "The page stays empty.", reference: "trace-last-1", device: null });
    expect(await seriousViolations()).toEqual([]);
  });

  it("says which release the person is on", async () => {
    vi.stubEnv("VITE_RELEASE", "2026.12.1");
    const api = fakeApi({ permissions: [] });

    await write(api);

    expect(sent(api)).toMatchObject({ appVersion: "2026.12.1" });
    vi.unstubAllEnvs();
  });

  it("sends the device once the person agrees", async () => {
    const api = fakeApi({ permissions: [] });

    await write(api, true);

    expect(sent(api).device).toMatch(/x\d+$/u);
  });

  it("is written in the reader's language", async () => {
    await open(fakeApi({ permissions: [] }), true);
    await screen.findByRole("checkbox");

    expect(untranslatedTexts({ isData: (text) => text.startsWith("trace-") })).toEqual([]);
  });
});
