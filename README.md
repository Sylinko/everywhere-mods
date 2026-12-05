# Everywhere Official Mods

Official optional extension mods for [Everywhere](https://github.com/Sylinko/Everywhere), built directly against the `Everywhere` submodule source host and distributed through [`Sylinko/everywhere-mod-registry`](https://github.com/Sylinko/everywhere-mod-registry).

## Repository Layout

- `Everywhere/` — Git submodule tracking `Sylinko/Everywhere` (source host & `Everywhere.Modding.Sdk`).
- `mods/` — Official mod projects and integration test suites grouped by area (for example `mods/web-search/`).
- `mods.json` — Declarative catalog driving release selection and registry manifest generation.
- `scripts/` — Target resolver, packer/verifier, and registry PR automation.
- `.github/workflows/release-mods.yml` — On-demand release workflow (no continuous PR CI to conserve Actions minutes).

## Local Development

1. Clone with recursive submodules:
   ```bash
   git clone --recursive https://github.com/Sylinko/everywhere-mods.git
   ```
2. Run headless `ModTestHost` integration tests locally:
   ```bash
   dotnet test mods/web-search/Everywhere.Mods.WebSearch.Tests/Everywhere.Mods.WebSearch.Tests.csproj -c Release
   ```
3. Pack a single mod archive:
   ```bash
   dotnet build mods/web-search/Everywhere.Mods.WebSearch.Sofya/Everywhere.Mods.WebSearch.Sofya.csproj -c Release -t:EverywherePack
   ```

## Publishing Releases & Signing Boundaries

- **Cryptographic signing lives exclusively in `Sylinko/everywhere-mod-registry`**: ECDSA P-256 index/package signing is performed when `registry-publish` runs after merging a registry PR (`MOD_REGISTRY_SIGNING_PRIVATE_KEY` stays strictly in `everywhere-mod-registry`).
- **Optional PR automation secret (`MOD_REGISTRY_PR_TOKEN`)**: Add a fine-grained PAT in `Sylinko/everywhere-mods` with **Contents: Read and write** and **Pull requests: Read and write** scoped to `Sylinko/everywhere-mod-registry`. If omitted, `release-mods.yml` still creates immutable `mod/<id>/v<version>` GitHub Releases and prints ready-to-copy `mod.json` snippets in the workflow summary.
- **Triggering a release**:
  - Push changes to `main`, then run **Release Official Mods** via `workflow_dispatch` (`targets`: `all`, `web-search`, or comma-separated mod IDs; `run_tests` defaults to `false` since tests run locally); **or**
  - Bump `<Version>` in the mod `.csproj`, push to `main`, and push tag `mod/<mod-id>/v<version>`.
