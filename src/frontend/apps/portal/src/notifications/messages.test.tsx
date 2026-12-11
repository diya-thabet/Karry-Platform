import { createMemoryHistory } from "@tanstack/react-router";
import { render, screen } from "@testing-library/react";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";
import { seriousViolations, untranslatedTexts } from "../testing/localization";
import { findTable } from "../testing/tables";

const admin = ["notifications.rules.manage", "identity.users.read"];
const message = {
  id: "0192f0c1-0000-7000-8000-00000000c001", recipientId: "0192f0c1-0000-7000-8000-00000000c0ff", channel: "whatsapp",
  text: "Karry : écart de stock", status: "failed", error: "no_number", createdAt: "2026-12-10T07:30:00Z",
};

async function open(api: ReturnType<typeof fakeApi>, pseudo = false) {
  const i18n = await createI18n({ language: "en", pseudo });
  render(<App i18n={i18n} auth={await signedInAuth()} api={api.client} history={createMemoryHistory({ initialEntries: ["/settings/messages"] })} />);
}

describe("phone messages (US-P3-NOT-01 AC3)", () => {
  it("shows what became of each message, and why one did not arrive", async () => {
    await open(fakeApi({ permissions: admin, phoneMessages: [message] }));
    await findTable("Phone messages");

    expect(screen.getByText("WhatsApp")).toBeInTheDocument();
    expect(screen.getByText("Failed")).toBeInTheDocument();
    expect(screen.getByText("This person has no phone number.")).toBeInTheDocument();
    expect(await seriousViolations()).toEqual([]);
  });

  it("asks for people's names only of someone who may read them", async () => {
    await open(fakeApi({ permissions: ["notifications.rules.manage"], phoneMessages: [message] }));
    await findTable("Phone messages");

    expect(screen.getByText("Someone no longer listed")).toBeInTheDocument();
  });

  it("says when no message was ever sent", async () => {
    await open(fakeApi({ permissions: admin }));

    expect(await screen.findByText("No message yet")).toBeInTheDocument();
  });

  it("is only for those who manage the company's notices", async () => {
    await open(fakeApi({ permissions: [] }));

    expect(await screen.findByText("You cannot see the company's messages")).toBeInTheDocument();
    expect(screen.queryByRole("table")).not.toBeInTheDocument();
  });

  it("is written in the reader's language, the message's own words aside", async () => {
    await open(fakeApi({ permissions: admin, phoneMessages: [message] }), true);
    await screen.findByRole("table");

    expect(untranslatedTexts({ isData: (text) => text === message.text || text === "WhatsApp" })).toEqual([]);
  });
});
