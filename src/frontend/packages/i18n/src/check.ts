import { IntlMessageFormat } from "intl-messageformat";

/** Keys and argument names in code-unit order: the report reads the same on every machine, whatever its locale. */
const ordinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);

/** Problems that make the catalogs unfit to ship (TC-P1-OFF-007). An empty list means the catalogs are consistent. */
export function checkCatalogs(catalogs: Record<string, Record<string, string>>, usedKeys: Iterable<string> = []): string[] {
  const languages = Object.keys(catalogs);
  const allKeys = new Set(languages.flatMap((language) => Object.keys(catalogs[language] ?? {})));

  return [
    ...[...allKeys].sort(ordinal).flatMap((key) => keyProblems(languages.map((language) => ({ language, key, message: catalogs[language]?.[key] })))),
    ...[...new Set(usedKeys)].filter((key) => !allKeys.has(key)).map((key) => `source uses unknown key "${key}"`),
  ];
}

/** One key in one language. */
interface Entry {
  language: string;
  key: string;
  message: string | undefined;
}

/** The problems of one key, language by language; the first readable message sets the placeholders the others must have. */
function keyProblems(entries: Entry[]): string[] {
  let reference: { language: string; names: string } | undefined;
  return entries.flatMap((entry) => {
    const reading = readEntry(entry);
    if ("problem" in reading) {
      return [reading.problem];
    }

    reference ??= { language: entry.language, names: reading.names };
    return reference.names === reading.names
      ? []
      : [`"${entry.key}": placeholders differ (${reference.language}: {${reference.names}}, ${entry.language}: {${reading.names}})`];
  });
}

/** The names of a message's placeholders, or why it cannot be shown. */
function readEntry({ language, key, message }: Entry): { names: string } | { problem: string } {
  if (message === undefined) {
    return { problem: `${language}: missing key "${key}"` };
  }

  if (message.trim() === "") {
    return { problem: `${language}: empty message "${key}"` };
  }

  try {
    return { names: [...argumentNames(new IntlMessageFormat(message, language).getAst())].sort(ordinal).join(",") };
  } catch (error) {
    return { problem: `${language}: invalid ICU message "${key}": ${(error as Error).message}` };
  }
}

/** Keys passed as string literals to t("…") in source code (dynamic keys are not detected). */
export function findUsedKeys(source: string): string[] {
  return [...source.matchAll(/\bt\(\s*["']([a-z][\w.-]*)["']/g)].map((match) => match[1] ?? "");
}

interface AstNode {
  value?: unknown;
  options?: Record<string, { value: AstNode[] }>;
  children?: AstNode[];
  type: number;
}

/** Literal (0) and pound (7) carry no argument; tags (8) wrap children. */
const withoutArgument = new Set([0, 7, 8]);

function* argumentNames(nodes: unknown): Generator<string> {
  for (const node of nodes as AstNode[]) {
    if (!withoutArgument.has(node.type) && typeof node.value === "string") {
      yield node.value;
    }

    for (const option of Object.values(node.options ?? {})) {
      yield* argumentNames(option.value);
    }

    if (node.children) {
      yield* argumentNames(node.children);
    }
  }
}
