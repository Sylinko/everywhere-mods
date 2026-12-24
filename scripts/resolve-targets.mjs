import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

function parseArgs(argv) {
  const options = {
    manifest: "mods.json",
    targets: null,
    tag: null,
    changedBase: null,
    changedHead: null,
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
      case "--changed-base":
        options.changedBase = argv[++i] || null;
        break;
      case "--changed-head":
        options.changedHead = argv[++i] || null;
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

function readProjectXmlStack(csprojPath, visited = new Set()) {
  const fullPath = path.resolve(csprojPath);
  if (visited.has(fullPath) || !fs.existsSync(fullPath)) {
    return [];
  }
  visited.add(fullPath);

  const xml = fs.readFileSync(fullPath, "utf8");
  const list = [xml];
  const projectDir = path.dirname(fullPath);
  const importRegex = /<Import\s+[^>]*Project\s*=\s*["']([^"']+)["'][^>]*\/?>/gi;
  for (const match of xml.matchAll(importRegex)) {
    const rawImport = match[1].trim();
    if (!rawImport || rawImport.includes("$(")) continue;
    const importedPath = path.resolve(projectDir, rawImport);
    if (fs.existsSync(importedPath)) {
      list.push(...readProjectXmlStack(importedPath, visited));
    }
  }
  return list;
}

function readTagFromStack(xmlList, tagName) {
  const pattern = new RegExp(`<${tagName}[^>]*>\\s*([^<\\s][^<]*?)\\s*</${tagName}>`, "i");
  for (const xml of xmlList) {
    const match = pattern.exec(xml);
    if (match) return match[1].trim();
  }
  return null;
}

function readCsprojVersion(csprojPath) {
  const xmlList = readProjectXmlStack(csprojPath);
  const version = readTagFromStack(xmlList, "Version");
  const id = readTagFromStack(xmlList, "EverywhereModId");
  if (!version || !id) {
    throw new Error(`Could not parse <Version> and <EverywhereModId> from '${csprojPath}'.`);
  }
  return { id, version };
}

function normalizePosixPath(value) {
  return String(value || "").replace(/\\/g, "/").replace(/\/+$/, "");
}

function getModOwnedDirectories(mod) {
  const dirs = new Set([normalizePosixPath(path.posix.dirname(normalizePosixPath(mod.project)))]);
  if (Array.isArray(mod.targets)) {
    for (const target of mod.targets) {
      if (target?.project) {
        dirs.add(normalizePosixPath(path.posix.dirname(normalizePosixPath(target.project))));
      }
    }
  }
  return [...dirs];
}

function readModsByIdAtRef(ref, manifestPath) {
  try {
    const raw = execFileSync("git", ["show", `${ref}:${normalizePosixPath(manifestPath)}`], {
      encoding: "utf8",
      stdio: ["ignore", "pipe", "ignore"],
    });
    const parsed = JSON.parse(raw);
    const entries = Array.isArray(parsed.mods) ? parsed.mods : [];
    return new Map(entries.map((entry) => [entry.id, JSON.stringify(entry)]));
  } catch {
    return new Map();
  }
}

function resolveChangedMods(allMods, manifestPath, baseRef, headRef) {
  const diffOutput = execFileSync("git", ["diff", "--name-only", baseRef, headRef], {
    encoding: "utf8",
    stdio: ["ignore", "pipe", "pipe"],
  });
  const changedFiles = diffOutput
    .split(/\r?\n/)
    .map((line) => normalizePosixPath(line.trim()))
    .filter(Boolean);

  if (changedFiles.length === 0) {
    return [];
  }

  const manifestPosix = normalizePosixPath(manifestPath);
  const hasManifestChanged = changedFiles.includes(manifestPosix);
  const previousModsById = hasManifestChanged ? readModsByIdAtRef(baseRef, manifestPosix) : new Map();

  return allMods.filter((mod) => {
    const ownedDirs = getModOwnedDirectories(mod);
    if (changedFiles.some((file) => ownedDirs.some((dir) => file.startsWith(`${dir}/`)))) {
      return true;
    }

    if (hasManifestChanged) {
      const previousJson = previousModsById.get(mod.id);
      if (previousJson !== JSON.stringify(mod)) {
        return true;
      }
    }

    return false;
  });
}

function resolveSelection(manifest, options) {
  const allMods = manifest.mods || [];
  if (allMods.length === 0) {
    throw new Error("mods.json does not declare any mods.");
  }

  let selected;
  if (options.changedBase) {
    const headRef = options.changedHead || "HEAD";
    selected = resolveChangedMods(allMods, options.manifest, options.changedBase, headRef);
  } else if (options.tag) {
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

  const packTasks = [];
  const runnerSet = new Set();
  const testMap = new Map();
  let hasMultiPlatform = false;

  for (const mod of selected) {
    const targets = Array.isArray(mod.targets) && mod.targets.length > 0 ? mod.targets : null;
    if (targets) {
      hasMultiPlatform = true;
      for (const target of targets) {
        const runner = target.runner || "ubuntu-24.04";
        runnerSet.add(runner);
        packTasks.push({
          id: mod.id,
          project: target.project || mod.project,
          runner,
          platform: target.platform,
          runtimeIdentifier: target.platform,
          isVariant: true,
          category: mod.category || "",
          labels: mod.labels || [],
          keywords: mod.keywords || [],
        });

        if (mod.testProject) {
          const key = `${runner}::${mod.testProject}`;
          if (!testMap.has(key)) {
            testMap.set(key, { runner, project: mod.testProject });
          }
        }
      }
    } else {
      const runner = mod.runner || "ubuntu-24.04";
      runnerSet.add(runner);
      packTasks.push({
        id: mod.id,
        project: mod.project,
        runner,
        platform: mod.platform || null,
        runtimeIdentifier: null,
        isVariant: false,
        category: mod.category || "",
        labels: mod.labels || [],
        keywords: mod.keywords || [],
      });

      if (mod.testProject) {
        const key = `${runner}::${mod.testProject}`;
        if (!testMap.has(key)) {
          testMap.set(key, { runner, project: mod.testProject });
        }
      }
    }
  }

  return {
    registryRepo: manifest.registryRepo,
    hasMods: selected.length > 0,
    mods: selected,
    packTasks,
    hasMultiPlatform,
    runners: [...runnerSet],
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
      `has_mods=${result.hasMods}`,
      `runners=${JSON.stringify(result.runners)}`,
      `mods=${JSON.stringify(result.mods)}`,
      `pack_tasks=${JSON.stringify(result.packTasks)}`,
      `has_multi_platform=${result.hasMultiPlatform}`,
      `test_projects=${JSON.stringify(result.testProjects)}`,
    ];
    fs.appendFileSync(options.githubOutput, `${lines.join("\n")}\n`, "utf8");
  }

  console.log(JSON.stringify(result, null, 2));
}

main();
