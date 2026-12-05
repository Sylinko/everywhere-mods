import fs from "node:fs";
import path from "node:path";

function parseArgs(argv) {
  const options = {
    manifest: "mods.json",
    targets: null,
    tag: null,
    githubOutput: null,
  };

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    switch (arg) {
      case "--manifest":
        options.manifest = argv[++i];
        break;
      case "--targets":
        options.targets = argv[++i] || null;
        break;
      case "--tag":
        options.tag = argv[++i] || null;
        break;
      case "--github-output":
        options.githubOutput = argv[++i] || null;
        break;
      default:
        throw new Error(`Unknown argument '${arg}'.`);
    }
  }

  return options;
}

function readCsprojVersion(csprojPath) {
  const xml = fs.readFileSync(csprojPath, "utf8");
  const versionMatch = /<Version>\s*([^<\s]+)\s*<\/Version>/i.exec(xml);
  const idMatch = /<EverywhereModId>\s*([^<\s]+)\s*<\/EverywhereModId>/i.exec(xml);
  if (!versionMatch || !idMatch) {
    throw new Error(`Could not parse <Version> and <EverywhereModId> from '${csprojPath}'.`);
  }
  return {
    id: idMatch[1],
    version: versionMatch[1],
  };
}

function resolveSelection(manifest, options) {
  const allMods = manifest.mods || [];
  if (allMods.length === 0) {
    throw new Error("mods.json does not declare any mods.");
  }

  let selected;
  if (options.tag) {
    const match = /^mod\/([^/]+)\/v(.+)$/.exec(options.tag);
    if (!match) {
      throw new Error(`Release tag '${options.tag}' must match 'mod/<mod-id>/v<version>'.`);
    }
    const [, modId, tagVersion] = match;
    const mod = allMods.find((entry) => entry.id === modId);
    if (!mod) {
      throw new Error(`Mod '${modId}' from tag '${options.tag}' was not found in mods.json.`);
    }
    const csprojInfo = readCsprojVersion(path.resolve(mod.project));
    if (csprojInfo.version !== tagVersion) {
      throw new Error(
        `Tag version '${tagVersion}' for '${modId}' does not match <Version>${csprojInfo.version}</Version> in '${mod.project}'.`,
      );
    }
    selected = [mod];
  } else {
    const rawTargets = (options.targets || "all").trim();
    if (rawTargets === "all") {
      selected = allMods;
    } else {
      const tokens = rawTargets.split(",").map((token) => token.trim()).filter(Boolean);
      const chosen = new Map();
      for (const token of tokens) {
        const matchedByGroup = allMods.filter((entry) => entry.group === token);
        if (matchedByGroup.length > 0) {
          for (const mod of matchedByGroup) {
            chosen.set(mod.id, mod);
          }
          continue;
        }

        const matchedById = allMods.find((entry) => entry.id === token);
        if (matchedById) {
          chosen.set(matchedById.id, matchedById);
          continue;
        }

        throw new Error(`Unknown target '${token}': does not match any group or mod id in mods.json.`);
      }
      selected = [...chosen.values()];
    }
  }

  const runners = [...new Set(selected.map((mod) => mod.runner || "ubuntu-24.04"))];
  const testMap = new Map();
  for (const mod of selected) {
    if (!mod.testProject) {
      continue;
    }
    const runner = mod.runner || "ubuntu-24.04";
    const key = `${runner}::${mod.testProject}`;
    if (!testMap.has(key)) {
      testMap.set(key, { runner, project: mod.testProject });
    }
  }

  return {
    registryRepo: manifest.registryRepo,
    mods: selected,
    runners,
    testProjects: [...testMap.values()],
  };
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const manifest = JSON.parse(fs.readFileSync(path.resolve(options.manifest), "utf8"));
  const result = resolveSelection(manifest, options);

  if (options.githubOutput) {
    const lines = [
      `registry_repo=${result.registryRepo}`,
      `runners=${JSON.stringify(result.runners)}`,
      `mods=${JSON.stringify(result.mods)}`,
      `test_projects=${JSON.stringify(result.testProjects)}`,
    ];
    fs.appendFileSync(options.githubOutput, `${lines.join("\n")}\n`, "utf8");
  }

  console.log(JSON.stringify(result, null, 2));
}

main();
