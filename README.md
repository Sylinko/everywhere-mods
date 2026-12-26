<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/hero-dark.jpg" />
    <source media="(prefers-color-scheme: light)" srcset="assets/hero-light.jpg" />
    <img alt="Everywhere Mods — Official and community extensions for Everywhere" src="assets/hero-light.jpg" width="840" />
  </picture>

  <h3>Official &amp; community extensions for <a href="https://github.com/Sylinko/Everywhere">Everywhere</a></h3>
  <p>Host your own signed mod feed, or submit mods here for official curation.</p>

  <p>
    <a href="#mods-catalog">Browse Mods</a> &middot;
    <a href="#build-a-mod">Build with AI</a> &middot;
    <a href="CONTRIBUTING.md">Submit a Mod</a> &middot;
    <a href="https://github.com/Sylinko/everywhere-mods/issues?q=is%3Aissue+is%3Aopen+label%3Amod-wishlist+sort%3Areactions-%2B1-desc">Wishlist</a>
  </p>

  <p>
    <a href="https://www.nuget.org/packages/Everywhere.Modding.Sdk"><img alt="Everywhere.Modding.Sdk on NuGet" src="https://img.shields.io/nuget/vpre/Everywhere.Modding.Sdk?label=SDK&color=3D8EEA" /></a>
    <a href="https://github.com/Sylinko/everywhere-mod-registry"><img alt="Official Mod Registry" src="https://img.shields.io/badge/registry-GitHub%20%2B%20CNB-FFBECB?labelColor=1E293B" /></a>
  </p>

  <p><strong>English</strong> &middot; <a href="README.zh-Hans.md">简体中文</a></p>
</div>

---

## Multi-Source Ecosystem

Everywhere's mod manager is **not locked to a single store**. You can subscribe to third-party signed sources directly in **Settings → Mods → Sources**, or submit stable, practical mods for inclusion in the built-in official catalog.

```mermaid
flowchart LR
    subgraph Creators["Three Publishing Paths"]
        direction TB
        A["Path A: Source PR here<br/>community-mods/&lt;mod-id&gt;/"]
        B["Path B: Independent Repo<br/>mods/&lt;mod-id&gt;/mod.json PR"]
        C["Path C: Self-Hosted Source<br/>Signed index.json on any HTTPS URL"]
    end

    R["Sylinko/everywhere-mod-registry<br/>SHA-256 verify · ECDSA P-256 sign · GitHub + CNB mirror"]
    Client["Everywhere Client<br/>Built-in Official Source + Custom Sources<br/>Hot-reloadable collectible ALCs"]

    A -- "Official CI builds &amp; opens PR" --> R
    B -- "Maintainer review &amp; merge" --> R
    R -- "Built-in default feed" --> Client
    C -. "User adds URL + Public Key" .-> Client
```

| Distribution Path | Best For | Trust & Publishing Model |
| :--- | :--- | :--- |
| **Self-hosted source** | Rapid iteration, niche workflows, or private team feeds | Run `Everywhere.Modding.Sdk build-index`, host anywhere, share URL or a [README badge](https://everywhere.sylinko.com/mods/badges). No official review required. |
| **Source PR to `everywhere-mods`** | Search providers, chat tools, themes, and focused utilities | Add source under [`community-mods/`](community-mods/). Official CI packs releases and syncs PRs to the official registry. |
| **Manifest PR to `everywhere-mod-registry`** | Larger mods with custom CI or independent release cadences | Publish immutable `.zip` releases in your own repo and open a [`mod.json` PR](https://github.com/Sylinko/everywhere-mod-registry). |

<a id="mods-catalog"></a>

## Mods Catalog

<!-- MODS_SHOWCASE:START -->

| Mod | Summary | Category | Maintainer |
| :--- | :--- | :--- | :--- |
| <img src="mods/ai-providers/Everywhere.Mods.OpenAIOAuth/Assets/OpenAI.svg" width="18" height="18" alt="" /> [**OpenAI OAuth**](mods/ai-providers/Everywhere.Mods.OpenAIOAuth)<br/>`everywhere.openai-oauth` | Sign in with your ChatGPT account via OpenAI OAuth to use Codex and GPT models in Everywhere. | `ai-providers` | Sylinko (Official) |
| <img src="mods/chat/Everywhere.Mods.InputPrediction/Assets/InputPrediction.svg" width="18" height="18" alt="" /> [**Input Prediction**](mods/chat/Everywhere.Mods.InputPrediction)<br/>`everywhere.input-prediction` | Suggests your next message in your own style. Press Tab to add it to your draft. | `productivity` | Sylinko (Official) |
| <img src="mods/speech/Everywhere.Mods.Speech/Assets/Speech.svg" width="18" height="18" alt="" /> [**Speech Recognition**](mods/speech/Everywhere.Mods.Speech)<br/>`everywhere.speech` | Provides extensible voice input for the chat composer and text selection toolbar, unified microphone capture, and native system speech engines. | `general` | Sylinko (Official) |
| <img src="mods/speech/Everywhere.Mods.Speech.SherpaOnnx/Assets/SherpaOnnx.svg" width="18" height="18" alt="" /> [**Sherpa-ONNX Speech Recognition**](mods/speech/Everywhere.Mods.Speech.SherpaOnnx)<br/>`everywhere.speech.sherpa-onnx` | Offline streaming Zipformer speech recognition engine powered by sherpa-onnx for the base Speech Recognition mod. | `general` | Sylinko (Official) |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Jina/Assets/Jina.svg" width="18" height="18" alt="" /> [**Jina Web Search**](mods/web-search/Everywhere.Mods.WebSearch.Jina)<br/>`everywhere.websearch.jina` | Adds Jina Search as an optional web search engine provider. | `search` | Sylinko (Official) |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Keenable/Assets/Keenable.svg" width="18" height="18" alt="" /> [**Keenable Web Search**](mods/web-search/Everywhere.Mods.WebSearch.Keenable)<br/>`everywhere.websearch.keenable` | Adds Keenable as an optional web search engine provider (supports both keyless public and API key modes). | `search` | Sylinko (Official) |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Parallel/Assets/Parallel.svg" width="18" height="18" alt="" /> [**Parallel Web Search**](mods/web-search/Everywhere.Mods.WebSearch.Parallel)<br/>`everywhere.websearch.parallel` | Adds Parallel Search MCP as an optional web search engine provider (works free without a key or with an optional Parallel API key). | `search` | Sylinko (Official) |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Serply/Assets/Serply.svg" width="18" height="18" alt="" /> [**Serply Web Search**](mods/web-search/Everywhere.Mods.WebSearch.Serply)<br/>`everywhere.websearch.serply` | Adds Serply Google SERP API as an optional web search engine provider. | `search` | Sylinko (Official) |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Sofya/Assets/Sofya.svg" width="18" height="18" alt="" /> [**Sofya Web Search**](mods/web-search/Everywhere.Mods.WebSearch.Sofya)<br/>`everywhere.websearch.sofya` | Adds Sofya as an optional web search engine provider. | `search` | Sylinko (Official) |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.UniFuncs/Assets/UniFuncs.png" width="18" height="18" alt="" /> [**UniFuncs Web Search**](mods/web-search/Everywhere.Mods.WebSearch.UniFuncs)<br/>`everywhere.websearch.unifuncs` | Adds UniFuncs as an optional web search engine provider. | `search` | Sylinko (Official) |
| <img src="community-mods/xionglongztz.window-opacity/Assets/Icon.svg" width="18" height="18" alt="" /> [**Window Opacity**](community-mods/xionglongztz.window-opacity)<br/>`xionglongztz.window-opacity` | Adds a chat window title bar extension button: dim the window when it loses focus, or keep it always transparent with mouse-wheel adjustable opacity. | `appearance` | [@xionglongztz](https://github.com/xionglongztz) |
| <img src="community-mods/xionglongztz.file-context-menu/Assets/Icon.svg" width="18" height="18" alt="" /> [**Ask Everywhere File Menu**](community-mods/xionglongztz.file-context-menu)<br/>`xionglongztz.file-context-menu` | Adds “Ask Everywhere” to the file right-click menu and attaches files passed to Everywhere (context menu or command line) to a new chat. | `utilities` | [@xionglongztz](https://github.com/xionglongztz) |

<!-- MODS_SHOWCASE:END -->

> [!NOTE]
> Can't find a mod you need? Open a [**Mod Wishlist**](https://github.com/Sylinko/everywhere-mods/issues/new?template=mod-wishlist.yml) issue or upvote [open ideas](https://github.com/Sylinko/everywhere-mods/issues?q=is%3Aissue+is%3Aopen+label%3Amod-wishlist+sort%3Areactions-%2B1-desc) so authors know what users want most.

<a id="build-a-mod"></a>

## Build a Mod in Minutes

### With AI Inside Everywhere (`everywhere.creator`)

Everywhere ships with a built-in **Creator** mod, the `everywhere-mod` skill, and an isolated Dev Host that loads, tests, and unloads `.zip` packages without touching your main profile. Enable **Creator** under **Settings → Mods**, open a chat, and try a starter prompt:

**Chat Tool — Quick Note**

```text
Create a mod with id alice.quick-note under community-mods/alice.quick-note/
that adds a "Quick Note" chat tool saving timestamped Markdown notes into
the mod data folder. Pack and verify unload in the Dev Host.
```

**Appearance — Pastel Theme**

```text
Create an appearance mod with id alice.pastel-theme that registers a soft
sky-blue and rose accent theme resource dictionary, packs cleanly, and
unloads without requiring a restart.
```

**Web Search — Self-Hosted SearXNG**

```text
Create a web search provider mod with id alice.searxng for a self-hosted
SearXNG instance, with URL and API key fields managed via
IModSettingsRegistry.
```

### Or Scaffold Manually

Prerequisites: [.NET 11 SDK](https://dotnet.microsoft.com/download) and Node.js 24+.

```bash
# 1. Create a community mod skeleton under community-mods/<id>/
node scripts/new-mod.mjs \
  --id alice.my-tool \
  --name "My Tool" \
  --description "Adds a practical tool to Everywhere." \
  --author "Alice" \
  --github alice \
  --category productivity

# 2. Point Everywhere.local.props at your local Everywhere install
#    (or init the Everywhere submodule), then pack the archive
dotnet build community-mods/alice.my-tool -c Release -t:EverywherePack

# 3. Update the README showcase & CODEOWNERS, then verify before opening a PR
node scripts/generate-catalog-readme.mjs && node scripts/validate-pr.mjs
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for naming boundaries, icon size limits (`<= 256 KiB`), and PR requirements, or generate README install/source badges at [everywhere.sylinko.com/mods/badges](https://everywhere.sylinko.com/mods/badges).

---

## Governance & Repository Docs

- [CONTRIBUTING.md](CONTRIBUTING.md) — Community submission rules, local build options, and pre-PR checks.
- [docs/RELEASING.md](docs/RELEASING.md) — Maintainer release workflow, registry PR automation, and signing boundaries.
- [TRADEMARK.md](https://github.com/Sylinko/Everywhere/blob/main/TRADEMARK.md) — Brand guidelines and reserved `everywhere*` / `sylinko*` identifiers.
- [LICENSE](LICENSE) — Official repository mods are licensed under **AGPL-3.0-only**; community mods under `community-mods/<mod-id>/` carry their own declared open-source license and [`EXCEPTIONS`](https://github.com/Sylinko/Everywhere/blob/main/EXCEPTIONS) permission.
