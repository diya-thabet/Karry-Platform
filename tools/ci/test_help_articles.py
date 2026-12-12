"""The help articles stay true to the app: both languages exist, and every button or field they name is on a screen."""
import json
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
HELP = ROOT / "docs/08-user-help"
CATALOGS = ROOT / "src/frontend/packages/i18n/src/catalogs"

# Bold text in an article is a label of the app; these are the articles' own headings.
HEADINGS = {"fr": {"Première pesée", "Deuxième pesée", "Un ticket est faux ?"}, "en": {"First pass", "Second pass", "Is a ticket wrong?"}}


def articles(language: str) -> dict[str, str]:
    base = HELP / language
    return {path.relative_to(base).as_posix(): path.read_text(encoding="utf-8") for path in sorted(base.rglob("*.md"))}


def is_on_a_screen(label: str, messages: list[str]) -> bool:
    """The label is a message of the app, its placeholders standing for anything; a message of almost only placeholders proves nothing."""
    for message in messages:
        literal = re.split(r"\{[^{}]*\}", message)
        if len("".join(literal).strip()) >= 3 and re.fullmatch(".+".join(re.escape(part) for part in literal), label):
            return True
    return False


def unknown_labels(language: str) -> list[str]:
    """The labels the language's articles name that no screen shows, each with its article."""
    messages = list(json.loads((CATALOGS / f"{language}.json").read_text(encoding="utf-8")).values())
    named = [(name, label) for name, text in articles(language).items() for label in re.findall(r"\*\*(.+?)\*\*", text)]
    return [f"{language}/{name}: {label}" for name, label in named if label not in HEADINGS[language] and not is_on_a_screen(label, messages)]


class HelpArticleTests(unittest.TestCase):
    def test_every_article_exists_in_french_and_in_english(self):
        french = set(articles("fr"))

        self.assertTrue(french)
        self.assertEqual(french, set(articles("en")))

    def test_every_label_an_article_names_is_in_the_app(self):
        self.assertEqual([], unknown_labels("fr") + unknown_labels("en"))

    def test_a_label_the_app_does_not_have_is_caught(self):
        self.assertTrue(is_on_a_screen("Net 24 000 kg", ["Net {value} kg"]))
        self.assertFalse(is_on_a_screen("Sign the ticket now", ["Sign the ticket"]))
        self.assertFalse(is_on_a_screen("Anything at all", ["{value}"]))


if __name__ == "__main__":
    unittest.main()
