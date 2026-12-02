import "@testing-library/jest-dom/vitest";
import { configure } from "@testing-library/react";

// As in the portal: a busy CI runner may take more than the default 1 s of findBy*/waitFor to load a lazy part.
configure({ asyncUtilTimeout: 5000 });

// jsdom lacks what Radix Select calls when it opens (real browsers have them); the desk's selects open in tests.
// Files that run in node have no DOM.
if (typeof Element !== "undefined") {
  Object.assign(Element.prototype, { scrollIntoView: () => undefined, hasPointerCapture: () => false, releasePointerCapture: () => undefined });
}
