import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";

function parseArgs(argv) {
  const options = {
    metadataDir: null,
    repoSlug: "Sylinko/everywhere-mods",
    registryRepo: "Sylinko/everywhere-mod-registry",
    channel: "stable",
    registryDir: null,
    dryRun: false,
  };

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    switch (arg) {
      case "--metadata-dir":
        options.metadataDir = argv[++i];
        break;
      case "--repo-slug":
        options.repoSlug = argv[++i];
        break;
      case "--registry-repo":
        options.registryRepo = argv[++i];
        break;
      case "--channel":
        options.channel = argv[++i] || "stable";
        break;
      case "--registry-dir":
        options.registryDir = argv[++i];
        break;
      case "--dry-run":
        options.dryRun = true;
        break;
      default:
        throw new Error(`Unknown argument '${arg}'.`);
    }
  }

  if (!options.metadataDir) {
    throw new Error("--metadata-dir is required.");
  }

  return options;
}

function loadMetadataEntries(metadataDir) {
  const resolvedDir = path.resolve(metadataDir);
  const files = fs
    .readdirSync(resolvedDir, { withFileTypes: true })
    .filter((entry) => entry.isFile() && entry.name.endsWith(".json"))
    .map((entry) => path.join(resolvedDir, entry.name))
    .sort();

  if (files.length === 0) {
    throw new Error(`No *.json package metadata files found in '${resolvedDir}'.`);
  }

  return files.map((filePath) => JSON.parse(fs.readFileSync(filePath, "utf8")));
}

function upsertModManifest(registryDir, entry, repoSlug, channel) {
  const modDir = path.join(registryDir, "mods", entry.id);
  const manifestPath = path.join(modDir, "mod.json");
  fs.mkdirSync(modDir, { recursive: true });

  const existing = fs.existsSync(manifestPath)
    ? JSON.parse(fs.readFileSync(manifestPath, "utf8"))
    : {
        $schema: "../../schemas/mod.schema.json",
        id: entry.id,
        versions: [],
      };

  if (entry.category) {
    existing.category = entry.category;
  }
  if (Array.isArray(entry.labels) && entry.labels.length > 0) {
    existing.labels = entry.labels;
  }
  if (Array.isArray(entry.keywords) && entry.keywords.length > 0) {
    existing.keywords = entry.keywords;
  }

  const encodedTag = encodeURIComponent(entry.releaseTag);
  const encodedArchive = encodeURIComponent(entry.archiveName);
  const sourceUrl = `https://github.com/${repoSlug}/releases/download/${encodedTag}/${encodedArchive}`;

  const versionRecord = {
    version: entry.version,
    sourceUrl,
    sha256: entry.sha256,
    publishedAt: entry.publishedAt,
    channels: [channel],
  };

  const versions = Array.isArray(existing.versions) ? [...existing.versions] : [];
  const index = versions.findIndex((item) => item.version === entry.version);
  if (index >= 0) {
    versions[index] = versionRecord;
  } else {
    versions.push(versionRecord);
  }
  existing.versions = versions;

  const ordered = {
    $schema: existing.$schema || "../../schemas/mod.schema.json",
    id: existing.id || entry.id,
    ...(existing.category ? { category: existing.category } : {}),
    ...(existing.labels ? { labels: existing.labels } : {}),
    ...(existing.keywords ? { keywords: existing.keywords } : {}),
    ...(existing.sortValues ? { sortValues: existing.sortValues } : {}),
    ...(typeof existing.isDefaultEnabled === "boolean" ? { isDefaultEnabled: existing.isDefaultEnabled } : {}),
    versions: existing.versions,
  };

  fs.writeFileSync(manifestPath, `${JSON.stringify(ordered, null, 2)}\n`, "utf8");
  return manifestPath;
}

async function openPullRequest({ registryRepo, token, head, base, title, body }) {
  const response = await fetch(`https://api.github.com/repos/${registryRepo}/pulls`, {
    method: "POST",
    headers: {
      Accept: "application/vnd.github+json",
      Authorization: `Bearer ${token}`,
      "User-Agent": "sylinko-everywhere-mods-ci",
      "Content-Type": "application/json",
    },
    body: JSON.stringify({ title, body, head, base }),
  });

  if (!response.ok) {
    const errorText = await response.text();
    throw new Error(`Failed to open registry PR on '${registryRepo}': HTTP ${response.status} ${errorText}`);
  }

  return await response.json();
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  const entries = loadMetadataEntries(options.metadataDir);

  if (options.dryRun) {
    const targetDir = path.resolve(options.registryDir || ".tmp-registry-preview");
    for (const entry of entries) {
      const updatedPath = upsertModManifest(targetDir, entry, options.repoSlug, options.channel);
      console.log(`[dry-run] Wrote ${updatedPath}`);
    }
    return;
  }

  const token = process.env.MOD_REGISTRY_PR_TOKEN || process.env.GITHUB_TOKEN;
  if (!token) {
    throw new Error("MOD_REGISTRY_PR_TOKEN (with contents:write + pull_requests:write on registry repo) is required.");
  }

  const workDir = fs.mkdtempSync(path.join(os.tmpdir(), "everywhere-registry-pr-"));
  try {
    const authedUrl = `https://x-access-token:${token}@github.com/${options.registryRepo}.git`;
    execFileSync("git", ["clone", "--depth", "1", authedUrl, workDir], { stdio: "inherit" });
    execFileSync("git", ["-C", workDir, "config", "user.name", "everywhere-mods-bot"], { stdio: "inherit" });
    execFileSync("git", ["-C", workDir, "config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com"], { stdio: "inherit" });

    const baseBranch = execFileSync("git", ["-C", workDir, "rev-parse", "--abbrev-ref", "HEAD"], {
      encoding: "utf8",
    }).trim();

    const stamp = new Date().toISOString().replace(/[:.]/g, "-");
    const hasOfficial = entries.some((e) => Array.isArray(e.labels) && e.labels.includes("official"));
    const hasCommunity = entries.some((e) => Array.isArray(e.labels) && e.labels.includes("community"));
    const batchSlug = hasOfficial && !hasCommunity
      ? "official-mods"
      : hasCommunity && !hasOfficial
        ? "community-mods"
        : "mods";
    const batchLabel = hasOfficial && !hasCommunity
      ? "official mods"
      : hasCommunity && !hasOfficial
        ? "community mods"
        : "mods";
    const branchName = entries.length === 1
      ? `publish/${entries[0].id}-${entries[0].version}-${stamp}`
      : `publish/${batchSlug}-${stamp}`;

    execFileSync("git", ["-C", workDir, "checkout", "-b", branchName], { stdio: "inherit" });

    for (const entry of entries) {
      upsertModManifest(workDir, entry, options.repoSlug, options.channel);
    }

    const status = execFileSync("git", ["-C", workDir, "status", "--porcelain"], { encoding: "utf8" }).trim();
    if (!status) {
      console.log("No registry manifest changes detected; skipping PR creation.");
      return;
    }

    execFileSync("git", ["-C", workDir, "add", "mods"], { stdio: "inherit" });
    const summaryList = entries.map((e) => `- \`${e.id}\` \`${e.version}\` (\`${e.sha256}\`)`).join("\n");
    const commitTitle = entries.length === 1
      ? `chore(mods): publish ${entries[0].id} ${entries[0].version}`
      : `chore(mods): publish ${entries.length} ${batchLabel} (${entries.map((e) => e.id).join(", ")})`;

    execFileSync("git", ["-C", workDir, "commit", "-m", commitTitle], { stdio: "inherit" });
    execFileSync("git", ["-C", workDir, "push", "origin", branchName], { stdio: "inherit" });

    const pr = await openPullRequest({
      registryRepo: options.registryRepo,
      token,
      head: branchName,
      base: baseBranch,
      title: commitTitle,
      body: `Automated release update from \`${options.repoSlug}\` (channel: \`${options.channel}\`).\n\n${summaryList}`,
    });

    console.log(`Opened registry PR: ${pr.html_url}`);
    if (process.env.GITHUB_STEP_SUMMARY) {
      fs.appendFileSync(
        process.env.GITHUB_STEP_SUMMARY,
        `\n### Registry Pull Request\n- ${pr.html_url}\n${summaryList}\n`,
        "utf8",
      );
    }
  } finally {
    fs.rmSync(workDir, { recursive: true, force: true });
  }
}

await main();
