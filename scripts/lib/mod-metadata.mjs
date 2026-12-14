import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

export const MAX_INLINE_ICON_BYTES = 32 * 1024;
export const MOD_ID_PATTERN = /^[a-z0-9]+(?:[._-][a-z0-9]+)*$/;
export const SEMVER_PATTERN = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/;
export const GITHUB_HANDLE_PATTERN = /^[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,37}[a-zA-Z0-9])?$/;
export const SHOWCASE_START_MARKER = "<!-- MODS_SHOWCASE:START -->";
export const SHOWCASE_END_MARKER = "<!-- MODS_SHOWCASE:END -->";

export function isReservedModId(id) {
  const normalized = String(id || "").toLowerCase();
  return (
    normalized === "everywhere" ||
    normalized.startsWith("everywhere.") ||
    normalized.startsWith("everywhere-") ||
    normalized.startsWith("everywhere_") ||
    normalized.includes("sylinko")
  );
}

export function normalizePosixPath(value) {
  return String(value || "").replace(/\\/g, "/").replace(/\/+$/, "");
}

function nonEmpty(value) {
  const trimmed = String(value ?? "").trim();
  return trimmed.length > 0 ? trimmed : null;
}

function evaluateProjectMetadata(projectAbs, repoRoot) {
  let rawOutput;
  try {
    rawOutput = execFileSync(
      "dotnet",
      [
        "msbuild",
        projectAbs,
        "-nologo",
        "-getProperty:EverywhereModId",
        "-getProperty:Version",
        "-getProperty:EverywhereModCategory",
        "-getProperty:EverywhereModAuthor",
        "-getProperty:EverywhereModLicense",
        "-getProperty:EverywhereModRepositoryDirectory",
        "-getProperty:EverywhereModIcon",
        "-getItem:EverywhereModLocalization",
      ],
      { cwd: repoRoot, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] },
    );
  } catch (error) {
    const stderr = String(error?.stderr || "").trim();
    const stdout = String(error?.stdout || "").trim();
    const detail = stderr || stdout || (error instanceof Error ? error.message : String(error));
    throw new Error(`Failed to evaluate MSBuild metadata for '${projectAbs}': ${detail}`);
  }

  const evaluated = JSON.parse(rawOutput);
  const props = evaluated.Properties ?? {};
  const locItems = Array.isArray(evaluated.Items?.EverywhereModLocalization)
    ? evaluated.Items.EverywhereModLocalization
    : [];

  const localizations = new Map();
  for (const item of locItems) {
    const lang = nonEmpty(item.Identity)?.toLowerCase();
    if (!lang) continue;
    localizations.set(lang, {
      name: nonEmpty(item.Name),
      description: nonEmpty(item.Description),
      readme: nonEmpty(item.Readme),
    });
  }

  return {
    csprojId: nonEmpty(props.EverywhereModId),
    version: nonEmpty(props.Version),
    category: nonEmpty(props.EverywhereModCategory),
    author: nonEmpty(props.EverywhereModAuthor),
    license: nonEmpty(props.EverywhereModLicense),
    repositoryDirectory: nonEmpty(props.EverywhereModRepositoryDirectory),
    iconRel: nonEmpty(props.EverywhereModIcon),
    localizations,
  };
}

export function loadCatalog(repoRoot) {
  const manifestPath = path.join(repoRoot, "mods.json");
  const manifest = JSON.parse(fs.readFileSync(manifestPath, "utf8"));
  const entries = Array.isArray(manifest.mods) ? manifest.mods : [];

  return {
    manifestPath,
    manifest,
    mods: entries.map((entry) => {
      const projectRel = normalizePosixPath(entry.project);
      const projectAbs = path.resolve(repoRoot, projectRel);
      const projectDirRel = normalizePosixPath(path.dirname(projectRel));
      const projectDirAbs = path.dirname(projectAbs);
      const exists = fs.existsSync(projectAbs);
      const metadata = exists
        ? evaluateProjectMetadata(projectAbs, repoRoot)
        : {
            csprojId: null,
            version: null,
            category: null,
            author: null,
            license: null,
            repositoryDirectory: null,
            iconRel: null,
            localizations: new Map(),
          };

      const iconRel = metadata.iconRel;
      const iconRepoRel = iconRel ? normalizePosixPath(path.join(projectDirRel, iconRel)) : null;
      const iconAbs = iconRel ? path.resolve(projectDirAbs, iconRel) : null;

      return {
        entry,
        projectRel,
        projectAbs,
        projectDirRel,
        projectDirAbs,
        csprojId: metadata.csprojId,
        version: metadata.version,
        category: metadata.category || entry.category || "general",
        author: metadata.author,
        license: metadata.license,
        repositoryDirectory: metadata.repositoryDirectory,
        iconRel,
        iconRepoRel,
        iconAbs,
        localizations: metadata.localizations,
      };
    }),
  };
}

function escapeTableCell(value) {
  return String(value || "")
    .replace(/\r?\n/g, " ")
    .replace(/\|/g, "\\|")
    .trim();
}

export function renderShowcaseTable(mods, locale) {
  const isZh = locale === "zh-hans";
  const headers = isZh
    ? ["Mod", "简介", "分类", "维护者"]
    : ["Mod", "Summary", "Category", "Maintainer"];

  if (mods.length === 0) {
    return isZh
      ? "_暂无已收录 Mod，欢迎通过 Pull Request 提交。_"
      : "_No mods listed yet. Open a Pull Request to submit the first one._";
  }

  const lines = [
    `| ${headers.join(" | ")} |`,
    `| :--- | :--- | :--- | :--- |`,
  ];

  for (const mod of mods) {
    const en = mod.localizations.get("en");
    const zh = mod.localizations.get("zh-hans");
    const loc = isZh ? zh || en : en || zh;
    const displayName = escapeTableCell(loc?.name || mod.entry.id);
    const summary = escapeTableCell(loc?.description || "");
    const category = `\`${escapeTableCell(mod.category)}\``;

    const iconTag =
      mod.iconRepoRel && mod.iconAbs && fs.existsSync(mod.iconAbs)
        ? `<img src="${mod.iconRepoRel}" width="18" height="18" alt="" /> `
        : "";
    const modCell = `${iconTag}[**${displayName}**](${mod.projectDirRel})<br/>\`${mod.entry.id}\``;

    const maintainers = Array.isArray(mod.entry.maintainers) ? mod.entry.maintainers : [];
    const officialAuthor = !mod.author || mod.author === "Sylinko Inc." ? "Sylinko" : mod.author;
    const maintainerCell =
      maintainers.length > 0
        ? maintainers.map((handle) => `[@${handle}](https://github.com/${handle})`).join(", ")
        : isZh
          ? `${escapeTableCell(officialAuthor)}（官方）`
          : `${escapeTableCell(officialAuthor)} (Official)`;

    lines.push(`| ${modCell} | ${summary} | ${category} | ${maintainerCell} |`);
  }

  return lines.join("\n");
}

export function replaceShowcaseSection(content, renderedTable, filePathLabel) {
  const startIndex = content.indexOf(SHOWCASE_START_MARKER);
  const endIndex = content.indexOf(SHOWCASE_END_MARKER);
  if (startIndex < 0 || endIndex < 0 || endIndex < startIndex) {
    throw new Error(`Missing showcase markers (${SHOWCASE_START_MARKER} / ${SHOWCASE_END_MARKER}) in ${filePathLabel}.`);
  }

  const before = content.slice(0, startIndex + SHOWCASE_START_MARKER.length);
  const after = content.slice(endIndex);
  return `${before}\n\n${renderedTable}\n\n${after}`;
}

export function renderCodeowners(mods) {
  const lines = [
    "# This file is generated by scripts/generate-catalog-readme.mjs. Do not edit directly.",
    "# Community mods under community-mods/<mod-id>/ that declare `maintainers` in mods.json are listed below.",
    "",
  ];

  const entries = [];
  for (const mod of mods) {
    const maintainers = Array.isArray(mod.entry.maintainers) ? mod.entry.maintainers : [];
    if (maintainers.length === 0) continue;
    const owners = maintainers.map((handle) => `@${handle}`).join(" ");
    entries.push(`/${mod.projectDirRel}/ ${owners}`);
  }

  if (entries.length === 0) {
    lines.push("# (No community mod entries registered yet.)");
  } else {
    lines.push(...entries);
  }

  return `${lines.join("\n")}\n`;
}
