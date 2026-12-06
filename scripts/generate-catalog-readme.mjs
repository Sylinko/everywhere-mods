import fs from "node:fs";
import path from "node:path";
import {
  loadCatalog,
  renderCodeowners,
  renderShowcaseTable,
  replaceShowcaseSection,
} from "./lib/mod-metadata.mjs";

function main() {
  const isCheckOnly = process.argv.includes("--check");
  const repoRoot = process.cwd();
  const { mods } = loadCatalog(repoRoot);

  const targets = [
    {
      path: path.join(repoRoot, "README.md"),
      nextContent: (current) => replaceShowcaseSection(current, renderShowcaseTable(mods, "en"), "README.md"),
    },
    {
      path: path.join(repoRoot, "README.zh-Hans.md"),
      nextContent: (current) => replaceShowcaseSection(current, renderShowcaseTable(mods, "zh-hans"), "README.zh-Hans.md"),
    },
    {
      path: path.join(repoRoot, ".github", "CODEOWNERS"),
      nextContent: () => renderCodeowners(mods),
    },
  ];

  const staleFiles = [];
  for (const target of targets) {
    const current = fs.existsSync(target.path) ? fs.readFileSync(target.path, "utf8") : "";
    const normalizedCurrent = current.replace(/\r\n/g, "\n");
    const generated = target.nextContent(normalizedCurrent);

    if (normalizedCurrent !== generated) {
      if (isCheckOnly) {
        staleFiles.push(path.relative(repoRoot, target.path));
      } else {
        fs.mkdirSync(path.dirname(target.path), { recursive: true });
        fs.writeFileSync(target.path, generated, "utf8");
        console.log(`Updated ${path.relative(repoRoot, target.path)}`);
      }
    }
  }

  if (isCheckOnly && staleFiles.length > 0) {
    throw new Error(
      `Generated files are out of date (${staleFiles.join(", ")}). Run 'node scripts/generate-catalog-readme.mjs'.`,
    );
  }

  if (!isCheckOnly && staleFiles.length === 0) {
    console.log("Showcase READMEs and CODEOWNERS are up to date.");
  }
}

main();
