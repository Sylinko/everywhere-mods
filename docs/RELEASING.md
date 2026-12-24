# Releasing Mods to the Official Registry

This document is for repository maintainers managing builds and releases in `Sylinko/everywhere-mods`.

## Signing Boundaries

- **Cryptographic signing lives exclusively in `Sylinko/everywhere-mod-registry`**: ECDSA P-256 index and artifact signatures are applied by `registry-publish` after a registry PR merges. `MOD_REGISTRY_SIGNING_PRIVATE_KEY` never leaves `everywhere-mod-registry`.
- **Optional PR automation secret (`MOD_REGISTRY_PR_TOKEN`)**: Add a fine-grained PAT in `Sylinko/everywhere-mods` with **Contents: Read and write** and **Pull requests: Read and write** scoped to `Sylinko/everywhere-mod-registry`. If omitted, `release-mods.yml` still creates immutable `mod/<id>/v<version>` GitHub Releases and writes dry-run `mod.json` snippets to the workflow summary.

## Triggering a Release

1. Update `<Version>` in the target mod's `.csproj` and verify `node scripts/generate-catalog-readme.mjs` and `node scripts/validate-pr.mjs` pass.
2. Push to `main`, then either:
   - Run **Release Mods** (`.github/workflows/release-mods.yml`) via `workflow_dispatch` or `gh workflow run` (`targets`: group name such as `community` or `web-search`, comma-separated mod IDs, or `all`; `dry_run` previews archives and registry manifests without creating tags/releases, attestations, or PRs; `run_tests` defaults to `false` to conserve Actions minutes):
     ```bash
     # Dry run first
     gh workflow run release-mods.yml -R Sylinko/everywhere-mods \
       -f targets=community -f channel=stable -f dry_run=true

     # Real release
     gh workflow run release-mods.yml -R Sylinko/everywhere-mods \
       -f targets=community -f channel=stable -f dry_run=false
     ```
   - **or** push tag `mod/<mod-id>/v<version>` pointing to `main`.

Tags containing a prerelease suffix (for example `v<major>.<minor>.<patch>-<prerelease>`) publish to the `canary` registry channel; standard SemVer tags publish to `stable`.

## Platform Metadata

- Single-platform managed mods declare `"platform"` (for example `"platform": "win"`) alongside `"runner"` in `mods.json`; CI sets `-p:EverywhereModPlatform=<platform>` without forcing a native `RuntimeIdentifier`.
- Multi-platform mods with native or per-OS payloads declare `"targets": [...]` in `mods.json`; CI builds each target with both `RuntimeIdentifier` and `EverywhereModPlatform`, then merges variants via `Everywhere.Modding.Sdk merge`.

## PR Check

`.github/workflows/pr-check.yml` validates catalog metadata with `scripts/validate-pr.mjs`, then runs `scripts/pack-and-verify.mjs` only for mods whose directories (or `mods.json` entries) changed in the pull request.

## Build Host Target

Official CI workflows build directly against the pinned `Everywhere/` submodule (`Everywhere.Core.csproj`). Official mods under `mods/` also set `EverywhereModToolsDirectory` in `mods/Directory.Build.props` to use the submodule's SDK tool output, while standalone mods under `community-mods/` use the tool assets bundled with their declared `Everywhere.Modding.Sdk` NuGet package. Because root `Directory.Build.props` marks `<EverywhereHost Condition="'$(EverywhereHost)' == ''">`, contributors without the full submodule checked out can build individual projects locally with `-p:EverywhereHost=<path-to-installed-everywhere>` or `Everywhere.local.props`.
