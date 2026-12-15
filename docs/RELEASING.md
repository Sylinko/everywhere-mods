# Releasing Mods to the Official Registry

This document is for repository maintainers managing builds and releases in `Sylinko/everywhere-mods`.

## Signing Boundaries

- **Cryptographic signing lives exclusively in `Sylinko/everywhere-mod-registry`**: ECDSA P-256 index and artifact signatures are applied by `registry-publish` after a registry PR merges. `MOD_REGISTRY_SIGNING_PRIVATE_KEY` never leaves `everywhere-mod-registry`.
- **Optional PR automation secret (`MOD_REGISTRY_PR_TOKEN`)**: Add a fine-grained PAT in `Sylinko/everywhere-mods` with **Contents: Read and write** and **Pull requests: Read and write** scoped to `Sylinko/everywhere-mod-registry`. If omitted, `release-mods.yml` still creates immutable `mod/<id>/v<version>` GitHub Releases and writes dry-run `mod.json` snippets to the workflow summary.

## Triggering a Release

1. Update `<Version>` in the target mod's `.csproj` and verify `node scripts/generate-catalog-readme.mjs` and `node scripts/validate-pr.mjs` pass.
2. Push to `main`, then either:
   - Run **Release Official Mods** (`.github/workflows/release-mods.yml`) via `workflow_dispatch` (`targets`: `all`, group name such as `web-search` or `community`, or comma-separated mod IDs; `run_tests` defaults to `false` to conserve Actions minutes); **or**
   - Push tag `mod/<mod-id>/v<version>` pointing to `main`.

Tags containing a prerelease suffix (for example `v<major>.<minor>.<patch>-<prerelease>`) publish to the `canary` registry channel; standard SemVer tags publish to `stable`.

## Build Host Target

Official CI workflows build directly against the pinned `Everywhere/` submodule (`Everywhere.Core.csproj`). Because `Directory.Build.props` also marks `<EverywhereHost Condition="'$(EverywhereHost)' == ''">`, contributors without the full submodule checked out can build individual projects locally with `-p:EverywhereHost=<path-to-installed-everywhere>` or `Everywhere.local.props`.
