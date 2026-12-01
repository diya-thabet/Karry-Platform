import axe from "axe-core";
import { pseudoClose, pseudoOpen } from "@karry/i18n";

/** Elements whose text is never translated: hidden, marked `translate="no"`, scripts, styles and a select's options. */
const shownAsIs = "[aria-hidden=true], [translate=no], script, style, option, select";

export interface UntranslatedOptions {
  /** More elements whose text is shown as it is, e.g. `time`. */
  alsoShownAsIs?: string;
  /** Text that is data shown as it is: amounts, counts, codes. */
  isData?: (text: string) => boolean;
}

const isPseudo = (text: string) => text.includes(pseudoOpen) || text.includes(pseudoClose);

/**
 * The page's texts that did not go through translation (TC-P1-OFF-007): rendered in the pseudo-locale, every
 * translated text carries its markers.
 */
export function untranslatedTexts({ alsoShownAsIs, isData = () => false }: UntranslatedOptions = {}): string[] {
  const skipped = alsoShownAsIs ? `${shownAsIs}, ${alsoShownAsIs}` : shownAsIs;
  const needsTranslation = (text: string) => text !== "" && !isData(text) && !isPseudo(text);
  const texts: string[] = [];
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    const text = node.textContent?.trim() ?? "";
    const skippedHere = node.parentElement?.closest(skipped) !== null;
    if (!skippedHere && needsTranslation(text)) {
      texts.push(text);
    }
  }

  return texts;
}

/** The page's serious and critical accessibility violations (colour contrast needs a real browser: jsdom has no layout). */
export async function seriousViolations(): Promise<string[]> {
  const result = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
  return result.violations.filter((v) => v.impact === "serious" || v.impact === "critical").map((v) => v.id);
}
