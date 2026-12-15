import fs from "node:fs";
import path from "node:path";
import {
  GITHUB_HANDLE_PATTERN,
  isReservedModId,
  MOD_ID_PATTERN,
} from "./lib/mod-metadata.mjs";

const ALLOWED_CATEGORIES = new Set(["search", "productivity", "automation", "appearance", "general"]);

function parseArgs(argv) {
  const options = {
    id: null,
    name: null,
    nameZh: null,
    description: null,
    descriptionZh: null,
    author: null,
    github: null,
    category: "productivity",
    license: "MIT",
    dryRun: false,
  };

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    switch (arg) {
      case "--id":
        options.id = argv[++i] || null;
        break;
      case "--name":
        options.name = argv[++i] || null;
        break;
      case "--name-zh":
        options.nameZh = argv[++i] || null;
        break;
      case "--description":
        options.description = argv[++i] || null;
        break;
      case "--description-zh":
        options.descriptionZh = argv[++i] || null;
        break;
      case "--author":
        options.author = argv[++i] || null;
        break;
      case "--github":
        options.github = argv[++i] || null;
        break;
      case "--category":
        options.category = argv[++i] || options.category;
        break;
      case "--license":
        options.license = argv[++i] || options.license;
        break;
      case "--dry-run":
        options.dryRun = true;
        break;
      case "--help":
      case "-h":
        printUsage();
        process.exit(0);
      default:
        throw new Error(`Unknown argument '${arg}'.`);
    }
  }

  return options;
}

function printUsage() {
  console.log(
    [
      "Usage:",
      "  node scripts/new-mod.mjs --id <author.mod-name> --name <English Name> --description <Summary> --author <Author> --github <github-handle> [options]",
      "",
      "Options:",
      "  --name-zh <Chinese Name>          Optional zh-hans display name",
      "  --description-zh <Summary>        Optional zh-hans description",
      "  --category <category>             search | productivity | automation | appearance | general (default: productivity)",
      "  --license <SPDX>                  SPDX expression (default: MIT)",
      "  --dry-run                         Validate arguments and print planned files without writing",
    ].join("\n"),
  );
}

function toPascalIdentifier(raw) {
  const parts = String(raw)
    .split(/[^a-zA-Z0-9]+/)
    .filter(Boolean)
    .map((segment) => segment.charAt(0).toUpperCase() + segment.slice(1));
  const combined = parts.join("");
  return /^[A-Za-z_]/.test(combined) ? combined : `Mod${combined}`;
}

function escapeXml(value) {
  return String(value)
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const missing = ["id", "name", "description", "author", "github"].filter((key) => !options[key]);
  if (missing.length > 0) {
    printUsage();
    throw new Error(`Missing required argument(s): ${missing.map((m) => `--${m}`).join(", ")}`);
  }

  if (!MOD_ID_PATTERN.test(options.id)) {
    throw new Error(`Invalid --id '${options.id}'. Must match ${MOD_ID_PATTERN}.`);
  }
  if (isReservedModId(options.id)) {
    throw new Error(`Mod ID '${options.id}' uses a reserved prefix/identifier ('everywhere*' or 'sylinko').`);
  }
  if (!ALLOWED_CATEGORIES.has(options.category)) {
    throw new Error(`Unsupported --category '${options.category}'. Allowed: ${[...ALLOWED_CATEGORIES].join(", ")}.`);
  }
  if (!GITHUB_HANDLE_PATTERN.test(options.github)) {
    throw new Error(`Invalid --github handle '${options.github}'.`);
  }

  const repoRoot = process.cwd();
  const modsJsonPath = path.join(repoRoot, "mods.json");
  const manifest = JSON.parse(fs.readFileSync(modsJsonPath, "utf8"));
  if ((manifest.mods || []).some((entry) => entry.id === options.id)) {
    throw new Error(`Mod '${options.id}' is already registered in mods.json.`);
  }

  const modRelDir = `community-mods/${options.id}`;
  const modAbsDir = path.join(repoRoot, modRelDir);
  if (fs.existsSync(modAbsDir)) {
    throw new Error(`Directory '${modRelDir}' already exists.`);
  }

  const pascalName = toPascalIdentifier(options.id);
  const entryClassName = `${pascalName}Mod`;
  const namespaceName = `CommunityMods.${pascalName}`;
  const csprojFileName = `${pascalName}.csproj`;
  const csprojRelPath = `${modRelDir}/${csprojFileName}`;

  const zhLocalization =
    options.nameZh || options.descriptionZh
      ? `\n    <EverywhereModLocalization Include="zh-hans">\n      <Name>${escapeXml(options.nameZh || options.name)}</Name>\n      <Description>${escapeXml(options.descriptionZh || options.description)}</Description>\n      <Readme>README.zh-Hans.md</Readme>\n    </EverywhereModLocalization>`
      : "";

  const files = new Map([
    [
      csprojRelPath,
      `<Project>

  <Import Project="../../Everywhere/src/Everywhere.Modding.Sdk/Sdk/Sdk.props"/>

  <PropertyGroup>
    <Version>1.0.0</Version>
    <EverywhereModId>${escapeXml(options.id)}</EverywhereModId>
    <EverywhereModCategory>${escapeXml(options.category)}</EverywhereModCategory>
    <EverywhereModAuthor>${escapeXml(options.author)}</EverywhereModAuthor>
    <EverywhereModLicense>${escapeXml(options.license)}</EverywhereModLicense>
    <EverywhereModLicenseFile>LICENSE</EverywhereModLicenseFile>
    <EverywhereModEntryType>${namespaceName}.${entryClassName}</EverywhereModEntryType>
    <EverywhereModIcon>Assets/Icon.svg</EverywhereModIcon>
    <EverywhereModRepositoryDirectory>${modRelDir}</EverywhereModRepositoryDirectory>
    <EverywhereEnableI18N>false</EverywhereEnableI18N>
    <RootNamespace>${namespaceName}</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
    <EverywhereModLocalization Include="en">
      <Name>${escapeXml(options.name)}</Name>
      <Description>${escapeXml(options.description)}</Description>
      <Readme>README.md</Readme>
    </EverywhereModLocalization>${zhLocalization}
  </ItemGroup>

  <ItemGroup>
    <ProjectReference
      Include="$(EverywhereRepoRoot)src/Everywhere.Modding.Sdk/Everywhere.Modding.Sdk.csproj"
      ReferenceOutputAssembly="false"
      Private="false"
      ExcludeAssets="all"
      GlobalPropertiesToRemove="$(_EverywhereHostPropertiesToRemove);TargetFramework"/>
  </ItemGroup>

  <ItemGroup>
    <Content Include="LICENSE" CopyToOutputDirectory="PreserveNewest"/>
  </ItemGroup>

  <Import Project="../../Everywhere/src/Everywhere.Modding.Sdk/Sdk/Sdk.targets"/>

</Project>
`,
    ],
    [
      `${modRelDir}/${entryClassName}.cs`,
      `using Everywhere.Modding.Abstractions;

namespace ${namespaceName};

/// <summary>
/// Entry point for the ${options.name} community mod.
/// </summary>
public sealed class ${entryClassName} : IMod
{
    /// <inheritdoc />
    public ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        return ValueTask.CompletedTask;
    }
}
`,
    ],
    [
      `${modRelDir}/Assets/Icon.svg`,
      `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="64" height="64">
  <rect width="64" height="64" rx="16" fill="#3D8EEA"/>
  <rect x="18" y="18" width="28" height="28" rx="8" fill="#FFFFFF"/>
</svg>
`,
    ],
    [
      `${modRelDir}/Everywhere.local.props.example`,
      `<Project>
  <PropertyGroup>
    <!-- Optional: point to an installed Everywhere folder instead of building the full Everywhere submodule -->
    <EverywhereHost>C:\\Program Files\\Everywhere</EverywhereHost>
  </PropertyGroup>
</Project>
`,
    ],
    [
      `${modRelDir}/README.md`,
      `# ${options.name}

<a href="https://everywhere.sylinko.com/mods/install/${encodeURIComponent(options.id)}">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=en" />
    <img alt="Install in Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=en" height="42" />
  </picture>
</a>

${options.description}
`,
    ],
    [
      `${modRelDir}/LICENSE`,
      `${options.license} License

Copyright (c) ${new Date().getFullYear()} ${options.author}
`,
    ],
  ]);

  if (options.nameZh || options.descriptionZh) {
    files.set(
      `${modRelDir}/README.zh-Hans.md`,
      `# ${options.nameZh || options.name}

<a href="https://everywhere.sylinko.com/mods/install/${encodeURIComponent(options.id)}">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=zh" />
    <img alt="一键安装至 Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=zh" height="42" />
  </picture>
</a>

${options.descriptionZh || options.description}
`,
    );
  }

  const newEntry = {
    id: options.id,
    group: "community",
    project: csprojRelPath,
    runner: "ubuntu-24.04",
    category: options.category,
    labels: ["community"],
    keywords: [options.category],
    maintainers: [options.github],
  };

  if (options.dryRun) {
    console.log(`[dry-run] Validated scaffold for '${options.id}':`);
    for (const relPath of files.keys()) {
      console.log(`  - ${relPath}`);
    }
    console.log(`[dry-run] mods.json entry:\n${JSON.stringify(newEntry, null, 2)}`);
    return;
  }

  for (const [relPath, content] of files) {
    const absPath = path.join(repoRoot, relPath);
    fs.mkdirSync(path.dirname(absPath), { recursive: true });
    fs.writeFileSync(absPath, content, "utf8");
  }

  manifest.mods = [...(manifest.mods || []), newEntry];
  fs.writeFileSync(modsJsonPath, `${JSON.stringify(manifest, null, 2)}\n`, "utf8");

  console.log(`Scaffolded community mod '${options.id}' at ${modRelDir}`);
  console.log("Next steps:");
  console.log(`  1. Implement your mod in ${modRelDir}/`);
  console.log(`  2. Pack locally: dotnet build ${modRelDir} -c Release -t:EverywherePack`);
  console.log("  3. Sync showcase & validate: node scripts/generate-catalog-readme.mjs && node scripts/validate-pr.mjs");
}

main();
