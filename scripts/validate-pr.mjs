import fs from "node:fs";
import path from "node:path";
import {
  GITHUB_HANDLE_PATTERN,
  isReservedModId,
  loadCatalog,
  MAX_MOD_ICON_BYTES,
  MOD_ID_PATTERN,
  normalizePosixPath,
  renderCodeowners,
  renderShowcaseTable,
  replaceShowcaseSection,
  SEMVER_PATTERN,
} from "./lib/mod-metadata.mjs";

function main() {
  const repoRoot = process.cwd();
  const errors = [];
  const { manifest, mods } = loadCatalog(repoRoot);

  if (!manifest.registryRepo || typeof manifest.registryRepo !== "string") {
    errors.push("mods.json must declare 'registryRepo'.");
  }

  const seenIds = new Set();
  for (const mod of mods) {
    const id = mod.entry.id;
    if (!id || !MOD_ID_PATTERN.test(id)) {
      errors.push(`Invalid mod id '${id}' in mods.json.`);
      continue;
    }
    if (seenIds.has(id)) {
      errors.push(`Duplicate mod id '${id}' in mods.json.`);
    }
    seenIds.add(id);

    if (!fs.existsSync(mod.projectAbs)) {
      errors.push(`Project file does not exist for '${id}': ${mod.projectRel}`);
      continue;
    }

    if (mod.csprojId !== id) {
      errors.push(`Mod '${id}' .csproj <EverywhereModId> ('${mod.csprojId}') does not match mods.json.`);
    }

    if (!mod.version || !SEMVER_PATTERN.test(mod.version)) {
      errors.push(`Mod '${id}' must declare a valid SemVer <Version> (found '${mod.version}').`);
    }

    if (!mod.repositoryDirectory || normalizePosixPath(mod.repositoryDirectory) !== mod.projectDirRel) {
      errors.push(
        `Mod '${id}' <EverywhereModRepositoryDirectory> ('${mod.repositoryDirectory}') must equal '${mod.projectDirRel}'.`,
      );
    }

    if (mod.iconRel) {
      if (!mod.iconAbs || !fs.existsSync(mod.iconAbs)) {
        errors.push(`Mod '${id}' declared <EverywhereModIcon> '${mod.iconRel}' was not found.`);
      } else {
        const bytes = fs.statSync(mod.iconAbs).size;
        if (bytes > MAX_MOD_ICON_BYTES) {
          errors.push(`Mod '${id}' icon '${mod.iconRel}' is ${bytes} bytes (> ${MAX_MOD_ICON_BYTES} bytes limit).`);
        }
      }
    }

    if (mod.entry.platform !== undefined) {
      if (typeof mod.entry.platform !== "string" || mod.entry.platform.trim().length === 0) {
        errors.push(`Mod '${id}' 'platform' in mods.json must be a non-empty string when declared.`);
      }
      if (mod.entry.targets !== undefined) {
        errors.push(`Mod '${id}' cannot declare both 'platform' and 'targets' in mods.json.`);
      }
    }

    if (mod.entry.targets !== undefined) {
      if (!Array.isArray(mod.entry.targets) || mod.entry.targets.length === 0) {
        errors.push(`Mod '${id}' 'targets' in mods.json must be a non-empty array when declared.`);
      } else {
        const seenPlatforms = new Set();
        for (const target of mod.entry.targets) {
          if (
            !target ||
            typeof target.platform !== "string" ||
            target.platform.trim().length === 0 ||
            typeof target.runner !== "string" ||
            target.runner.trim().length === 0
          ) {
            errors.push(`Mod '${id}' contains an invalid 'targets' entry; each target requires non-empty 'platform' and 'runner'.`);
            continue;
          }
          if (seenPlatforms.has(target.platform)) {
            errors.push(`Mod '${id}' declares duplicate platform '${target.platform}' in 'targets'.`);
          }
          seenPlatforms.add(target.platform);
        }
      }
    }

    const labels = Array.isArray(mod.entry.labels) ? mod.entry.labels : [];
    const isUnderCommunityDir = mod.projectRel.startsWith("community-mods/");
    const hasCommunityLabel = labels.includes("community");
    const isCommunity = isUnderCommunityDir || hasCommunityLabel;

    if (isCommunity) {
      if (!isUnderCommunityDir || mod.projectDirRel !== `community-mods/${id}`) {
        errors.push(`Community mod '${id}' must reside directly under 'community-mods/${id}/' (found '${mod.projectDirRel}').`);
      }
      if (mod.entry.group !== "community") {
        errors.push(`Community mod '${id}' must declare "group": "community" in mods.json.`);
      }
      if (labels.includes("official")) {
        errors.push(`Community mod '${id}' must not carry the "official" label.`);
      }
      if (isReservedModId(id)) {
        errors.push(`Community mod '${id}' cannot use reserved 'everywhere*' or 'sylinko*' identifiers.`);
      }
      if (!mod.author || mod.author === "Sylinko Inc.") {
        errors.push(`Community mod '${id}' must explicitly set <EverywhereModAuthor> to the author's name (not 'Sylinko Inc.').`);
      }
      if (!mod.license) {
        errors.push(`Community mod '${id}' must explicitly declare <EverywhereModLicense>.`);
      }
      if (!fs.existsSync(path.join(mod.projectDirAbs, "LICENSE"))) {
        errors.push(`Community mod '${id}' must include a local LICENSE file in '${mod.projectDirRel}/LICENSE'.`);
      }
      if (!fs.existsSync(path.join(mod.projectDirAbs, "README.md"))) {
        errors.push(`Community mod '${id}' must include '${mod.projectDirRel}/README.md'.`);
      }
      const maintainers = Array.isArray(mod.entry.maintainers) ? mod.entry.maintainers : [];
      if (maintainers.length === 0 || maintainers.some((handle) => !GITHUB_HANDLE_PATTERN.test(String(handle || "")))) {
        errors.push(`Community mod '${id}' must declare valid GitHub usernames in mods.json 'maintainers'.`);
      }
    } else if (!mod.projectRel.startsWith("mods/")) {
      errors.push(`Mod '${id}' project must live under 'mods/'.`);
    }
  }

  for (const check of [
    {
      file: "README.md",
      render: (current) => replaceShowcaseSection(current, renderShowcaseTable(mods, "en"), "README.md"),
    },
    {
      file: "README.zh-Hans.md",
      render: (current) => replaceShowcaseSection(current, renderShowcaseTable(mods, "zh-hans"), "README.zh-Hans.md"),
    },
    {
      file: ".github/CODEOWNERS",
      render: () => renderCodeowners(mods),
    },
  ]) {
    const absPath = path.join(repoRoot, check.file);
    if (!fs.existsSync(absPath)) {
      errors.push(`Missing required file '${check.file}'.`);
      continue;
    }
    const current = fs.readFileSync(absPath, "utf8").replace(/\r\n/g, "\n");
    try {
      const expected = check.render(current);
      if (current !== expected) {
        errors.push(`'${check.file}' is out of sync with mods.json. Run 'node scripts/generate-catalog-readme.mjs'.`);
      }
    } catch (error) {
      errors.push(error instanceof Error ? error.message : String(error));
    }
  }

  if (errors.length > 0) {
    console.error("Validation failed:");
    for (const message of errors) {
      console.error(`  - ${message}`);
    }
    process.exit(1);
  }

  console.log(`Validated ${mods.length} mod(s) cleanly.`);
}

main();
