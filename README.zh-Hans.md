<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/hero-dark.jpg" />
    <source media="(prefers-color-scheme: light)" srcset="assets/hero-light.jpg" />
    <img alt="Everywhere Mods — Everywhere 官方与社区扩展模组生态" src="assets/hero-light.jpg" width="840" />
  </picture>

  <h3><a href="https://github.com/Sylinko/Everywhere">Everywhere</a> 官方与社区 Mod 广场</h3>
  <p>既可自建签名源自由分发，也欢迎投稿由官方仓库收录。</p>

  <p>
    <a href="#mods-catalog">浏览 Mod</a> &middot;
    <a href="#build-a-mod">用 AI 做 Mod</a> &middot;
    <a href="CONTRIBUTING.md">投稿指南</a> &middot;
    <a href="https://github.com/Sylinko/everywhere-mods/issues?q=is%3Aissue+is%3Aopen+label%3Amod-wishlist+sort%3Areactions-%2B1-desc">愿望单</a>
  </p>

  <p>
    <a href="https://www.nuget.org/packages/Everywhere.Modding.Sdk"><img alt="Everywhere.Modding.Sdk on NuGet" src="https://img.shields.io/nuget/vpre/Everywhere.Modding.Sdk?label=SDK&color=3D8EEA" /></a>
    <a href="https://github.com/Sylinko/everywhere-mod-registry"><img alt="Official Mod Registry" src="https://img.shields.io/badge/registry-GitHub%20%2B%20CNB-FFBECB?labelColor=1E293B" /></a>
  </p>

  <p><a href="README.md">English</a> &middot; <strong>简体中文</strong></p>
</div>

---

## 开放多源生态

Everywhere 的 Mod 管理器**不锁定单一商店**。开发者可以随时维护并签名自己的第三方源供用户订阅；同时，如果你做出了稳定、实用的 Mod，也欢迎通过以下通道投稿收编进官方内置仓库（含 GitHub + CNB 国内加速镜像）。

```mermaid
flowchart LR
    subgraph Creators["三条发布与收编路径"]
        direction TB
        A["路径 A：源码 PR 到本仓库<br/>community-mods/&lt;mod-id&gt;/"]
        B["路径 B：独立仓库维护<br/>向 registry 提交 mod.json PR"]
        C["路径 C：第三方自建源<br/>签名 index.json 托管至任意 HTTPS 地址"]
    end

    R["Sylinko/everywhere-mod-registry<br/>SHA-256 校验 · ECDSA P-256 签名 · GitHub + CNB 双端镜像"]
    Client["Everywhere 客户端<br/>内置官方源 + 任意自定义源<br/>支持可回收 ALC 热重载"]

    A -- "官方 CI 自动打包并同步 PR" --> R
    B -- "维护者审核合并" --> R
    R -- "默认内置商店" --> Client
    C -. "用户在设置 → 模组 → 源中添加 URL 与公钥" .-> Client
```

| 分发路径 | 适合场景 | 维护与审核方式 |
| :--- | :--- | :--- |
| **自建第三方源** | 快速实验、垂直场景、团队私有分发 | 用 `Everywhere.Modding.Sdk build-index` 签名生成 `index.json`，放至任意 HTTPS 地址并分享链接或 [README 订阅徽章](https://everywhere.sylinko.com/zh/mods/badges)，**无需官方审核**。 |
| **源码 PR 到 `everywhere-mods`** | 搜索引擎、聊天工具、主题外观、轻量实用插件 | 将源码放在 `community-mods/<mod-id>/`；合并后由官方 CI 打包发版并自动同步到官方商店，**零 CI 运维成本**。 |
| **清单 PR 到 `everywhere-mod-registry`** | 体积较大或需要独立发版节奏的中大型 Mod | 在自己仓库发布不可变 `.zip` Release，提交 [`mod.json` PR](https://github.com/Sylinko/everywhere-mod-registry) 申请收录。 |

<a id="mods-catalog"></a>

## 已收录 Mod

<!-- MODS_SHOWCASE:START -->

| Mod | 简介 | 分类 | 维护者 |
| :--- | :--- | :--- | :--- |
| <img src="mods/ai-providers/Everywhere.Mods.OpenAIOAuth/Assets/OpenAI.svg" width="18" height="18" alt="" /> [**OpenAI OAuth**](mods/ai-providers/Everywhere.Mods.OpenAIOAuth)<br/>`everywhere.openai-oauth` | 通过 OpenAI OAuth 使用 ChatGPT 账号登录，在 Everywhere 中直接调用 GPT 与 Codex 模型。 | `ai-providers` | Sylinko（官方） |
| <img src="mods/speech/Everywhere.Mods.Speech/Assets/Speech.svg" width="18" height="18" alt="" /> [**语音识别**](mods/speech/Everywhere.Mods.Speech)<br/>`everywhere.speech` | 为聊天输入框和划词工具栏提供可扩展的语音输入能力、统一麦克风采集与系统原生语音识别引擎。 | `general` | Sylinko（官方） |
| <img src="mods/speech/Everywhere.Mods.Speech.SherpaOnnx/Assets/SherpaOnnx.svg" width="18" height="18" alt="" /> [**Sherpa-ONNX 离线语音识别**](mods/speech/Everywhere.Mods.Speech.SherpaOnnx)<br/>`everywhere.speech.sherpa-onnx` | 基于 sherpa-onnx 的离线流式 Zipformer 语音识别引擎扩展，作为基础“语音识别”模组的引擎插件。 | `general` | Sylinko（官方） |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Jina/Assets/Jina.svg" width="18" height="18" alt="" /> [**Jina 网络搜索**](mods/web-search/Everywhere.Mods.WebSearch.Jina)<br/>`everywhere.websearch.jina` | 将 Jina Search 添加为可选的网络搜索引擎提供商。 | `search` | Sylinko（官方） |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Keenable/Assets/Keenable.svg" width="18" height="18" alt="" /> [**Keenable 网络搜索**](mods/web-search/Everywhere.Mods.WebSearch.Keenable)<br/>`everywhere.websearch.keenable` | 将 Keenable 添加为可选的网络搜索引擎提供商（支持免密钥公共访问与 API 密钥模式）。 | `search` | Sylinko（官方） |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Parallel/Assets/Parallel.svg" width="18" height="18" alt="" /> [**Parallel 网络搜索**](mods/web-search/Everywhere.Mods.WebSearch.Parallel)<br/>`everywhere.websearch.parallel` | 将 Parallel Search MCP 添加为可选的网络搜索引擎提供商（支持免密钥免费使用或配置 API 密钥提升限额）。 | `search` | Sylinko（官方） |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Serply/Assets/Serply.svg" width="18" height="18" alt="" /> [**Serply 网络搜索**](mods/web-search/Everywhere.Mods.WebSearch.Serply)<br/>`everywhere.websearch.serply` | 将 Serply Google SERP API 添加为可选的网络搜索引擎提供商。 | `search` | Sylinko（官方） |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.Sofya/Assets/Sofya.svg" width="18" height="18" alt="" /> [**Sofya 网络搜索**](mods/web-search/Everywhere.Mods.WebSearch.Sofya)<br/>`everywhere.websearch.sofya` | 将 Sofya 添加为可选的网络搜索引擎提供商。 | `search` | Sylinko（官方） |
| <img src="mods/web-search/Everywhere.Mods.WebSearch.UniFuncs/Assets/UniFuncs.png" width="18" height="18" alt="" /> [**UniFuncs 网络搜索**](mods/web-search/Everywhere.Mods.WebSearch.UniFuncs)<br/>`everywhere.websearch.unifuncs` | 将 UniFuncs 添加为可选的网络搜索引擎提供商。 | `search` | Sylinko（官方） |
| <img src="community-mods/xionglongztz.chat-titlebar/Assets/Icon.svg" width="18" height="18" alt="" /> [**聊天标题栏按钮扩展 API**](community-mods/xionglongztz.chat-titlebar)<br/>`xionglongztz.chat-titlebar` | 允许其它模组在 Everywhere 聊天窗口右上角（内置按钮左侧）添加自定义标题栏按钮。 | `general` | [@xionglongztz](https://github.com/xionglongztz) |
| <img src="community-mods/xionglongztz.chat-titlebar-demo/Assets/Icon.svg" width="18" height="18" alt="" /> [**聊天标题栏按钮演示**](community-mods/xionglongztz.chat-titlebar-demo)<br/>`xionglongztz.chat-titlebar-demo` | 演示消费模组：在聊天窗口标题栏新增一个示例按钮。 | `general` | [@xionglongztz](https://github.com/xionglongztz) |
| <img src="community-mods/xionglongztz.window-opacity/Assets/Icon.svg" width="18" height="18" alt="" /> [**窗口透明度**](community-mods/xionglongztz.window-opacity)<br/>`xionglongztz.window-opacity` | 在聊天窗口标题栏添加一个按钮：窗口失焦时变暗，或让窗口始终透明并用鼠标滚轮调整透明度。 | `appearance` | [@xionglongztz](https://github.com/xionglongztz) |

<!-- MODS_SHOWCASE:END -->

> [!NOTE]
> 没找到想要的功能？欢迎提交 [**Mod 愿望单**](https://github.com/Sylinko/everywhere-mods/issues/new?template=mod-wishlist.yml)，或去 [需求列表](https://github.com/Sylinko/everywhere-mods/issues?q=is%3Aissue+is%3Aopen+label%3Amod-wishlist+sort%3Areactions-%2B1-desc) 点 👍 投票，高票想法更容易被社区作者认领。

<a id="build-a-mod"></a>

## 几分钟做出你的第一个 Mod

### 方式一：直接在 Everywhere 里用 AI 生成（`everywhere.creator`）

Everywhere 内置了 **Creator** 模组、`everywhere-mod` 开发技能与隔离的 Dev Host，可以在不干扰主配置的前提下完成编写、打包与热卸载验证。在 **设置 → 模组** 启用 **Creator** 后，可直接复制下面的提示词起步：

**聊天工具 — 快速笔记**

```text
在 community-mods/alice.quick-note/ 下创建一个 id 为 alice.quick-note 的 Mod：
提供“快速笔记”聊天工具，把带时间戳的 Markdown 笔记保存到 Mod 数据目录，
并在 Dev Host 中验证打包与卸载。
```

**主题外观 — 淡蓝樱粉主题**

```text
创建一个 id 为 alice.pastel-theme 的外观 Mod：
注册一套淡蓝与樱粉点缀的资源字典主题，
要求能干净打包并支持热卸载（无需重启）。
```

**网络搜索 — 自建 SearXNG**

```text
创建一个 id 为 alice.searxng 的搜索扩展 Mod：
接入自建 SearXNG 实例，并通过 IModSettingsRegistry
在设置页配置接口地址和密钥。
```

### 方式二：手动脚手架

环境要求：[.NET 11 SDK](https://dotnet.microsoft.com/download) 与 Node.js 24+。

```bash
# 1. 在 community-mods/<id>/ 生成社区 Mod 骨架
node scripts/new-mod.mjs \
  --id alice.my-tool \
  --name "My Tool" \
  --name-zh "我的工具" \
  --description "Practical extension for Everywhere." \
  --description-zh "为 Everywhere 提供实用扩展。" \
  --author "Alice" \
  --github alice \
  --category productivity

# 2. 通过 Everywhere.local.props 指向本机安装的 Everywhere
#    （或初始化 Everywhere 子模块），随后打包
dotnet build community-mods/alice.my-tool -c Release -t:EverywherePack

# 3. 同步目录展示墙与 CODEOWNERS，并通过静态校验
node scripts/generate-catalog-readme.mjs && node scripts/validate-pr.mjs
```

命名边界、图标大小限制（`<= 256 KiB`）与完整投稿规范见 [CONTRIBUTING.md](CONTRIBUTING.md)；也可前往 [everywhere.sylinko.com/zh/mods/badges](https://everywhere.sylinko.com/zh/mods/badges) 生成一键安装与订阅徽章。

---

## 文档与规范

- [CONTRIBUTING.md](CONTRIBUTING.md) — 投稿规范、本地构建与 PR 前校验流程。
- [docs/RELEASING.md](docs/RELEASING.md) — 维护者发版、自动化提 PR 与私钥签名边界说明。
- [TRADEMARK.md](https://github.com/Sylinko/Everywhere/blob/main/TRADEMARK.md) — 品牌规范与保留命名（禁止使用 `everywhere*` / `sylinko*`）。
- [LICENSE](LICENSE) — 本仓库官方扩展采用 **AGPL-3.0-only**；`community-mods/<mod-id>/` 下的社区 Mod 适用各自声明的开源协议与 [`EXCEPTIONS`](https://github.com/Sylinko/Everywhere/blob/main/EXCEPTIONS) 模组附加许可。
