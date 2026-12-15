# Contributing to Everywhere Mods

Everywhere supports an **open, multi-source mod ecosystem**. Third-party creators can publish signed feeds independently, or submit practical, stable mods here for official curation.

## Three Ways to Distribute a Mod

| Path | Best For | Maintenance & Review |
| :--- | :--- | :--- |
| **Self-hosted source** | Rapid experimentation, private feeds, or full publishing independence | Build and sign `index.json` via `Everywhere.Modding.Sdk`; users subscribe via **Mods → Sources** or a one-click badge from [everywhere.sylinko.com/mods/badges](https://everywhere.sylinko.com/mods/badges). No official review needed. |
| **Source PR to `everywhere-mods`** | Lightweight tools, themes, search providers, and utilities | Place source under `community-mods/<mod-id>/`. After review, official CI builds, releases, and opens the registry PR for you. |
| **Manifest PR to [`everywhere-mod-registry`](https://github.com/Sylinko/everywhere-mod-registry)** | Complex mods with custom CI or independent release schedules | Publish immutable `.zip` releases in your own repo, then open a PR adding `mods/<mod-id>/mod.json`. |

---

## Building Your First Mod

### Option 1: Build Inside Everywhere with AI (`everywhere.creator`)

Everywhere ships with a built-in creator agent (`everywhere.creator`), the `everywhere-mod` skill, and an isolated Dev Host that hot-reloads collectible mods:

1. Enable **Creator** under **Settings → Mods** and start a new chat.
2. Describe the mod you want, ask Everywhere to scaffold it under `community-mods/<your.mod-id>/` (or a standalone folder), build with `EverywherePack`, and verify unload in the Dev Host.
3. Once your mod behaves cleanly, run the repository sync/check scripts below before opening a PR.

### Option 2: Scaffold Manually

Prerequisites: [.NET 11 SDK](https://dotnet.microsoft.com/download) and Node.js 24+.

1. **Scaffold a community mod skeleton**:
   ```bash
   node scripts/new-mod.mjs \
     --id alice.my-tool \
     --name "My Tool" \
     --name-zh "我的工具" \
     --description "Short English summary shown in the mod catalog." \
     --description-zh "显示在模组商店中的简短中文介绍。" \
     --author "Alice" \
     --github alice \
     --category productivity \
     --license MIT
   ```
2. **Build and pack locally**:
   - **Against an installed Everywhere app** (fastest, no submodule checkout needed): copy `Everywhere.local.props.example` to `Everywhere.local.props`, set `<EverywhereHost>` to your Everywhere installation folder (`.app` bundle on macOS), and run:
     ```bash
     dotnet build community-mods/alice.my-tool -c Release -t:EverywherePack
     ```
   - **Against the source submodule** (after `git submodule update --init --recursive`):
     ```bash
     dotnet build community-mods/alice.my-tool -c Release -t:EverywherePack
     ```
3. **Test hot-load & unload**: Import the generated `.zip` from `bin/Release/.../` in Everywhere's Dev Host or test host, exercise its features, then disable it and confirm clean retirement (`IsRestartRequired == false` whenever practical).

---

## Community Mod Requirements

When submitting source code under `community-mods/<mod-id>/`:

1. **Naming & Brand Boundaries**:
   - Use an author-scoped lowercase ID matching `^[a-z0-9]+(?:[._-][a-z0-9]+)*$` (e.g., `alice.note-pad`).
   - Do **not** use `everywhere`, any `everywhere.` / `everywhere-` / `everywhere_` prefix, or `sylinko` anywhere in the ID (reserved per [`TRADEMARK.md`](https://github.com/Sylinko/Everywhere/blob/main/TRADEMARK.md)).
   - Do **not** use reserved Everywhere/Sylinko brand marks or mascot **Evy** artwork as your mod's icon without permission from the applicable rights holder (see [`TRADEMARK.md`](https://github.com/Sylinko/Everywhere/blob/main/TRADEMARK.md)).
2. **Metadata & Ownership**:
   - Explicitly set `<EverywhereModAuthor>`, `<EverywhereModLicense>`, and bundle your `LICENSE` file in the mod directory (`<Content Include="LICENSE" CopyToOutputDirectory="PreserveNewest"/>`).
   - Set `<EverywhereModRepositoryDirectory>community-mods/<mod-id></EverywhereModRepositoryDirectory>`.
   - Add your GitHub username(s) to `"maintainers"` in `mods.json` so `.github/CODEOWNERS` notifies you on future PRs touching your mod.
   - Do not modify files outside your mod's directory, `mods.json`, generated `CODEOWNERS`, and generated README showcases.
3. **Icons & Documentation**:
   - Declare `<EverywhereModIcon>` pointing to a file `<= 256 KiB` (`.svg`, `.png`, `.jpg`, `.jpeg`, or `.webp`).
   - Provide `README.md` with clear setup/usage notes and at least English metadata in `.csproj` (`zh-hans` localization is strongly appreciated). You can include an adaptive **Install in Everywhere** badge generated at [everywhere.sylinko.com/mods/badges](https://everywhere.sylinko.com/mods/badges) (pre-filled automatically by `scripts/new-mod.mjs`).
4. **Runtime Hygiene**:
   - Keep `InitializeAsync` fast and cancellable, register all host handles and `MonoMod.RuntimeDetour` hooks with `context.Register(...)` so disabling releases the collectible `AssemblyLoadContext`, and never hardcode API keys or collect user telemetry without consent.
   - Respect the boundaries in Everywhere's [`mod-policy-and-guidelines.md`](https://github.com/Sylinko/skills/blob/main/skills/everywhere-mod/references/mod-policy-and-guidelines.md) and [`EXCEPTIONS`](https://github.com/Sylinko/Everywhere/blob/main/EXCEPTIONS).

---

## Pre-PR Check (Required)

Before committing and opening your PR, regenerate the catalog tables & `CODEOWNERS` and run the fast static validator:

```bash
node scripts/generate-catalog-readme.mjs
node scripts/validate-pr.mjs
```

Wait for maintainer review after CI passes `PR Check`. Once merged, a maintainer can publish your mod via `.github/workflows/release-mods.yml` into `everywhere-mod-registry`.
