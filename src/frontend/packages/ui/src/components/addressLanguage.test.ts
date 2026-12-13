import { rememberAddressLanguage, savedLanguage } from "./Switchers";

describe("the language named on the address (P2.13 follow-up)", () => {
  beforeEach(() => { localStorage.clear(); });

  it("becomes the device's language when nothing was chosen, so it is still there after sign-in", () => {
    rememberAddressLanguage("?lang=en");

    expect(savedLanguage()).toBe("en");
  });

  it("never replaces the person's own choice", () => {
    rememberAddressLanguage("?lang=en");
    rememberAddressLanguage("?lang=ar");

    expect(savedLanguage()).toBe("en");
  });

  it.each(["", "?lang=", "?lang=de", "?language=en"])("ignores %o", (search) => {
    rememberAddressLanguage(search);

    expect(savedLanguage()).toBeNull();
  });
});
