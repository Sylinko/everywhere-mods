import crypto from "node:crypto";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

const MAX_MOD_ICON_BYTES = 256 * 1024;

function parseArgs(argv) {
  const options = {
    project: null,
    host: null,
    output: "dist",
    configuration: "Release",
    platform: null,
    runtimeIdentifier: null,
    isVariant: false,
    category: null,
    labels: [],
    keywords: [],
  };

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    switch (arg) {
      case "--project":
        options.project = argv[++i];
        break;
      case "--host":
        options.host = argv[++i] || null;
        break;
      case "--output":
        options.output = argv[++i];
        break;
      case "--configuration":
        options.configuration = argv[++i];
        break;
      case "--platform":
        options.platform = argv[++i] || null;
        break;
      case "--runtime-identifier":
        options.runtimeIdentifier = argv[++i] || null;
        break;
      case "--variant":
        options.isVariant = true;
        break;
      case "--category":
        options.category = argv[++i] || null;
        break;
      case "--labels":
        options.labels = (argv[++i] || "").split(",").map((v) => v.trim()).filter(Boolean);
        break;
      case "--keywords":
        options.keywords = (argv[++i] || "").split(",").map((v) => v.trim()).filter(Boolean);
        break;
      default:
        throw new Error(`Unknown argument '${arg}'.`);
    }
  }

  if (!options.project) {
    throw new Error("--project is required.");
  }
  if (options.isVariant && !options.platform) {
    throw new Error("--variant requires --platform.");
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

function readTagValue(xmlList, tagName) {
  const pattern = new RegExp(`<${tagName}[^>]*>\\s*([^<\\s][^<]*?)\\s*</${tagName}>`, "i");
  for (const xml of xmlList) {
    const match = pattern.exec(xml);
    if (match) return match[1].trim();
  }
  return null;
}

function sha256Hex(filePath) {
  const hash = crypto.createHash("sha256");
  hash.update(fs.readFileSync(filePath));
  return hash.digest("hex");
}

function findPackageZip(projectDir, configuration, modId, version, runtimeIdentifier) {
  const expectedFileName = `${modId}-${version}.zip`;
  const binRoot = path.join(projectDir, "bin", configuration);
  if (!fs.existsSync(binRoot)) {
    throw new Error(`Build output directory not found: ${binRoot}`);
  }

  const matches = [];
  const stack = [binRoot];
  while (stack.length > 0) {
    const current = stack.pop();
    for (const entry of fs.readdirSync(current, { withFileTypes: true })) {
      const fullPath = path.join(current, entry.name);
      if (entry.isDirectory()) {
        stack.push(fullPath);
      } else if (entry.isFile() && entry.name === expectedFileName) {
        matches.push(fullPath);
      }
    }
  }

  if (matches.length === 0) {
    throw new Error(`Could not locate packed archive '${expectedFileName}' under '${binRoot}'.`);
  }

  if (runtimeIdentifier) {
    const normalizedMatches = matches.filter((candidate) => {
      const posix = candidate.replace(/\\/g, "/");
      return posix.includes(`/${runtimeIdentifier}/`);
    });
    if (normalizedMatches.length > 0) {
      return normalizedMatches[0];
    }
  }

  return matches[0];
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const projectPath = path.resolve(options.project);
  const projectDir = path.dirname(projectPath);
  const outputDir = path.resolve(options.output);

  const xmlList = readProjectXmlStack(projectPath);
  const modId = readTagValue(xmlList, "EverywhereModId");
  const version = readTagValue(xmlList, "Version");
  const iconRelPath = readTagValue(xmlList, "EverywhereModIcon");
  const repoDir = readTagValue(xmlList, "EverywhereModRepositoryDirectory");
  const category = options.category || readTagValue(xmlList, "EverywhereModCategory");

  if (!modId || !version) {
    throw new Error(`Project '${projectPath}' must define <EverywhereModId> and <Version>.`);
  }

  if (iconRelPath) {
    let iconPath = path.resolve(projectDir, iconRelPath);
    if (!fs.existsSync(iconPath) && repoDir) {
      iconPath = path.resolve(process.cwd(), repoDir, iconRelPath);
    }
    if (!fs.existsSync(iconPath)) {
      throw new Error(`Declared <EverywhereModIcon> does not exist: ${iconPath}`);
    }
    const iconSize = fs.statSync(iconPath).size;
    if (iconSize > MAX_MOD_ICON_BYTES) {
      throw new Error(
        `Icon '${iconRelPath}' for '${modId}' is ${iconSize} bytes, exceeding the ${MAX_MOD_ICON_BYTES}-byte registry icon limit.`,
      );
    }
  }

  const buildArgs = [
    "build",
    projectPath,
    "-c",
    options.configuration,
    "-t:EverywherePack",
  ];
  if (options.runtimeIdentifier) {
    buildArgs.push(`-p:RuntimeIdentifier=${options.runtimeIdentifier}`);
  }
  if (options.platform) {
    buildArgs.push(`-p:EverywhereModPlatform=${options.platform}`);
  }
  if (options.host) {
    const hostPath = path.resolve(options.host);
    if (!fs.existsSync(path.join(hostPath, "mod-host.json"))) {
      throw new Error(`Invalid host directory '${hostPath}': missing mod-host.json.`);
    }
    buildArgs.push(`-p:EverywhereHost=${hostPath}`);
  }

  execFileSync("dotnet", buildArgs, { stdio: "inherit" });

  const packagePath = findPackageZip(projectDir, options.configuration, modId, version, options.runtimeIdentifier);
  const sha256 = sha256Hex(packagePath);

  if (options.isVariant) {
    const variantDir = path.join(outputDir, "variants", modId);
    fs.mkdirSync(variantDir, { recursive: true });
    const variantArchiveName = `${modId}-${version}-${options.platform}.zip`;
    const stagedZipPath = path.join(variantDir, variantArchiveName);
    fs.copyFileSync(packagePath, stagedZipPath);

    const metadata = {
      id: modId,
      version,
      platform: options.platform,
      archiveName: variantArchiveName,
      sha256,
      category: category || undefined,
      labels: options.labels.length > 0 ? options.labels : undefined,
      keywords: options.keywords.length > 0 ? options.keywords : undefined,
    };

    const metadataPath = path.join(variantDir, `${modId}-${options.platform}.json`);
    fs.writeFileSync(metadataPath, `${JSON.stringify(metadata, null, 2)}\n`, "utf8");
    console.log(`Packed variant ${variantArchiveName} (sha256: ${sha256}) -> ${metadataPath}`);
    return;
  }

  const archiveName = path.basename(packagePath);
  fs.mkdirSync(outputDir, { recursive: true });
  const stagedZipPath = path.join(outputDir, archiveName);
  fs.copyFileSync(packagePath, stagedZipPath);

  const metadata = {
    id: modId,
    version,
    platform: options.platform || undefined,
    releaseTag: `mod/${modId}/v${version}`,
    archiveName,
    sha256,
    category: category || undefined,
    labels: options.labels.length > 0 ? options.labels : undefined,
    keywords: options.keywords.length > 0 ? options.keywords : undefined,
    publishedAt: Math.floor(Date.now() / 1000),
  };

  const metadataPath = path.join(outputDir, `${modId}.json`);
  fs.writeFileSync(metadataPath, `${JSON.stringify(metadata, null, 2)}\n`, "utf8");
  console.log(`Packed ${archiveName} (sha256: ${sha256}) -> ${metadataPath}`);
}

main();
