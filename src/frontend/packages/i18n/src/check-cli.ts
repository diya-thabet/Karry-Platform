// CI: `pnpm --filter @karry/i18n check:catalogs`: catalogs consistent, and every key used by the UI exists.
import { readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { checkCatalogs, findUsedKeys } from "./check.ts";
import { catalogs } from "./catalogs.ts";

// fileURLToPath, not .pathname: on Windows the pathname is "/E:/…", which join turns into "E:\E:\…".
const root = fileURLToPath(new URL("../../../", import.meta.url));
// User-facing text lives in the apps and the design system only.
const sources = ["apps", "packages/ui"].flatMap((folder) => files(join(root, folder)));

// A function, not a constant: `sources` above calls `files` before a constant here would have its value.
function isBuilt(name: string): boolean {
  return ["node_modules", "dist", "storybook-static"].includes(name);
}

function files(directory: string): string[] {
  return readdirSync(directory).flatMap((name) => {
    const path = join(directory, name);
    if (isBuilt(name)) return [];
    if (statSync(path).isDirectory()) return files(path);
    return /\.(ts|tsx)$/.test(name) && !/\.(test|stories)\.tsx?$/.test(name) ? [path] : [];
  });
}

const used = sources.flatMap((path) => findUsedKeys(readFileSync(path, "utf8")));
const problems = checkCatalogs(catalogs, used);
for (const problem of problems) console.error(`✗ ${problem}`);
const count = (n: number) => String(n);
console.log(`${count(Object.keys(catalogs.fr).length)} keys in ${Object.keys(catalogs).join(", ")}, ${count(new Set(used).size)} used in ${count(sources.length)} source files: ${count(problems.length)} problem(s)`);
process.exit(problems.length === 0 ? 0 : 1);
