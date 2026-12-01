import axe from "axe-core";
import { pseudoClose, pseudoOpen } from "@karry/i18n";

/** Elements whose text is never translated: hidden, marked `translate="no"`, scripts, styles and a select's options. */
export const shownAsIs = "[aria-hidden=true], [translate=no], script, style, option, select";

export interface UntranslatedOptions {
  /** Where to look; the whole page by default. */
  root?: Node;
  /** A selector of the elements whose text is shown as it is; {@link shownAsIs} by default. */
  skip?: string;
  /** Text that is data shown as it is: amounts, counts, codes. */
  isData?: (text: string) => boolean;
}

const isPseudo = (text: string) => text.includes(pseudoOpen) || text.includes(pseudoClose);

/**
 * The texts that did not go through translation (TC-P1-OFF-007): rendered in the pseudo-locale, every translated text
 * carries its markers.
 */
export function untranslatedTexts({ root = document.body, skip = shownAsIs, isData = () => false }: UntranslatedOptions = {}): string[] {
  const needsTranslation = (text: string) => text !== "" && !isData(text) && !isPseudo(text);
  const texts: string[] = [];
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    const text = node.textContent?.trim() ?? "";
    const skipped = node.parentElement?.closest(skip) !== null;
    if (!skipped && needsTranslation(text)) {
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
