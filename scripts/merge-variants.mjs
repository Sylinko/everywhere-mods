import crypto from "node:crypto";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

function parseArgs(argv) {
  const options = {
    variantsDir: "dist/variants",
    output: "dist",
    sdkDll: null,
    modsJson: null,
  };

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    switch (arg) {
      case "--variants-dir":
        options.variantsDir = argv[++i];
        break;
      case "--output":
        options.output = argv[++i];
        break;
      case "--sdk-dll":
        options.sdkDll = argv[++i];
        break;
      case "--mods-json":
        options.modsJson = argv[++i];
        break;
      default:
        throw new Error(`Unknown argument '${arg}'.`);
    }
  }

  if (!options.sdkDll || !options.modsJson) {
    throw new Error("--sdk-dll and --mods-json are required.");
  }

  return options;
}

function sha256Hex(filePath) {
  const hash = crypto.createHash("sha256");
  hash.update(fs.readFileSync(filePath));
  return hash.digest("hex");
}

function parseModsList(modsJsonInput) {
  let raw = modsJsonInput;
  if (!modsJsonInput.trim().startsWith("[") && !modsJsonInput.trim().startsWith("{")) {
    raw = fs.readFileSync(path.resolve(modsJsonInput), "utf8");
  }
  const parsed = JSON.parse(raw);
  if (Array.isArray(parsed)) return parsed;
  if (Array.isArray(parsed.mods)) return parsed.mods;
  throw new Error("Expected --mods-json to be a JSON array or catalog object with a 'mods' array.");
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const variantsRoot = path.resolve(options.variantsDir);
  const outputDir = path.resolve(options.output);
  const sdkDll = path.resolve(options.sdkDll);

  if (!fs.existsSync(sdkDll)) {
    throw new Error(`SDK assembly not found: ${sdkDll}`);
  }

  const mods = parseModsList(options.modsJson);
  const multiPlatformMods = mods.filter((mod) => Array.isArray(mod.targets) && mod.targets.length > 0);
  if (multiPlatformMods.length === 0) {
    console.log("No multi-platform mods selected for merge.");
    return;
  }

  fs.mkdirSync(outputDir, { recursive: true });

  for (const mod of multiPlatformMods) {
    const modVariantDir = path.join(variantsRoot, mod.id);
    if (!fs.existsSync(modVariantDir)) {
      throw new Error(`Missing variants directory for '${mod.id}': ${modVariantDir}`);
    }

    const metaFiles = fs
      .readdirSync(modVariantDir, { withFileTypes: true })
      .filter((entry) => entry.isFile() && entry.name.endsWith(".json"))
      .map((entry) => JSON.parse(fs.readFileSync(path.join(modVariantDir, entry.name), "utf8")));

    const byPlatform = new Map();
    for (const item of metaFiles) {
      if (!item.platform || !item.archiveName) {
        throw new Error(`Invalid variant metadata in '${modVariantDir}'.`);
      }
      byPlatform.set(item.platform, item);
    }

    const expectedPlatforms = mod.targets.map((target) => target.platform);
    const missingPlatforms = expectedPlatforms.filter((platform) => !byPlatform.has(platform));
    if (missingPlatforms.length > 0) {
      throw new Error(`Mod '${mod.id}' is missing variant packages for platforms: ${missingPlatforms.join(", ")}.`);
    }

    const orderedRecords = [...expectedPlatforms]
      .sort()
      .map((platform) => byPlatform.get(platform));

    const versions = new Set(orderedRecords.map((record) => record.version));
    if (versions.size !== 1) {
      throw new Error(`Mod '${mod.id}' variant versions disagree: ${[...versions].join(", ")}.`);
    }

    const baseline = orderedRecords[0];
    const archiveName = `${mod.id}-${baseline.version}.zip`;
    const mergedZipPath = path.join(outputDir, archiveName);
    const inputZipPaths = orderedRecords.map((record) => {
      const zipPath = path.join(modVariantDir, record.archiveName);
      if (!fs.existsSync(zipPath)) {
        throw new Error(`Missing variant archive '${zipPath}'.`);
      }
      return zipPath;
    });

    console.log(`==> Merging ${inputZipPaths.length} platform variants for ${mod.id} -> ${archiveName}`);
    execFileSync("dotnet", [sdkDll, "merge", mergedZipPath, ...inputZipPaths], { stdio: "inherit" });

    const sha256 = sha256Hex(mergedZipPath);
    const finalMetadata = {
      id: mod.id,
      version: baseline.version,
      releaseTag: `mod/${mod.id}/v${baseline.version}`,
      archiveName,
      sha256,
      category: baseline.category || mod.category || undefined,
      labels: Array.isArray(baseline.labels) && baseline.labels.length > 0 ? baseline.labels : mod.labels || undefined,
      keywords: Array.isArray(baseline.keywords) && baseline.keywords.length > 0 ? baseline.keywords : mod.keywords || undefined,
      publishedAt: Math.floor(Date.now() / 1000),
    };

    const finalMetadataPath = path.join(outputDir, `${mod.id}.json`);
    fs.writeFileSync(finalMetadataPath, `${JSON.stringify(finalMetadata, null, 2)}\n`, "utf8");
    console.log(`Merged ${archiveName} (sha256: ${sha256}) -> ${finalMetadataPath}`);
  }
}

main();
