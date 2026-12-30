// Embed the editor checks in the isolated, dependency-free classic script.
import { stripTypeScriptTypes } from "node:module";
import { readFileSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
const spa = new URL("../../../spa/ayrport/", import.meta.url);
const prettier = createRequire(new URL("package.json", spa))("prettier");
const js = new URL("public/studio-kit/v1/ember.js", spa);
const source = readFileSync(
  new URL("src/app/features/game-designer/ember.ts", spa),
  "utf8",
);
const checks =
  source.slice(
    source.indexOf("const bindings"),
    source.indexOf("const route"),
  ) + source.slice(source.indexOf("const integer"));
const body = stripTypeScriptTypes(checks).replaceAll(
  "export function",
  "function",
);
const script = readFileSync(js, "utf8").replace(
  /\/\/ VALIDATION START[\s\S]*?\/\/ VALIDATION END/,
  () => "// VALIDATION START\n" + body + "\n// VALIDATION END",
);
const formatted = (
  await prettier.format(script, {
    ...(await prettier.resolveConfig(js.pathname)),
    parser: "babel",
  })
).replace(
  /\/\/ ART START[\s\S]*?\/\/ ART END/,
  () => script.match(/\/\/ ART START[\s\S]*?\/\/ ART END/)[0],
);
if (process.argv.includes("--write")) writeFileSync(js, formatted);
else if (formatted !== readFileSync(js, "utf8"))
  throw Error(
    "Refresh Ember validation with node test/creation/ember/validation.mjs --write",
  );
