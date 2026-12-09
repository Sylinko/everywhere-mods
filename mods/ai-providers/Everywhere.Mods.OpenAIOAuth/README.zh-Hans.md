# OpenAI OAuth (`everywhere.openai-oauth`)

支持通过 OpenAI OAuth（`auth.openai.com`）登录你的 ChatGPT 账号，并在 Everywhere 的**预设（Preset）**与**进阶（Advanced）**助手配置中直接使用受支持的 GPT 与 Codex 模型。

## 主要特性

- 基于浏览器的 PKCE OAuth 授权流程，并对返回的 OIDC ID Token 执行严格 RS256 签名与声明校验。
- Mod 隔离加密存储凭据（`credentials/openai-oauth` + 系统级密钥保护），不在 `settings.json` 中存放任何密钥或令牌。
- 支持多账号管理，可在模组设置页或任意助手的“认证方式”中登录、切换、重新授权和退出账号。
- 遇到 `401 Unauthorized` 时自动执行有界单次刷新令牌并重放请求。
- 强制遵循 ChatGPT 账号模式请求规范（`system` 自动映射为 `developer`，本地工具自动转换为 `additional_tools`）。

## 配置方式

1. 在**模组**页面中启用本模组。
2. 打开 **设置 > 模组 > OpenAI OAuth**，或在助手配置中选择预设提供方 **OpenAI** 并在**认证方式**下拉框中登录 ChatGPT 账号。

## 关于其他第三方 OAuth 登录与可扩展性

本模组当前仅专注于 OpenAI / ChatGPT OAuth 接入，暂不作为通用基础模组对外提供跨模组扩展点。Everywhere 宿主层的认证基础设施（`Everywhere.Authentication`、`IAuthenticationProvider` 与 `IAccountModelCatalogProvider`）已支持各第三方 OAuth 登录作为独立模组各自实现。

如果未来开发新的 Mod 并明确需要基于本模组进行扩展，或希望在公共层抽象更多通用 OAuth/OIDC 能力，欢迎随时联系 **Everywhere** 的开发者（可通过 [GitHub Discussions](https://github.com/Sylinko/Everywhere/discussions) 或 [Issues](https://github.com/Sylinko/Everywhere/issues) 提出需求）。
