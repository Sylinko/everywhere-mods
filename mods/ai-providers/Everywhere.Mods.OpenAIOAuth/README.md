# OpenAI OAuth (`everywhere.openai-oauth`)

Enables signing in with your ChatGPT account via OpenAI OAuth (`auth.openai.com`) and using supported GPT and Codex models directly inside Everywhere's **Preset** and **Advanced** assistant configurations.

## Features

- Browser-based PKCE authorization flow with verified RS256 OIDC ID token checks.
- Encrypted, mod-isolated token storage (`credentials/openai-oauth`) backed by OS secret protection (`NativeSecretStore` + AES-256-GCM) — no secrets are stored in `settings.json`.
- Multi-account management directly inside both Mod Settings and any assistant's **Authentication** selector.
- Automatic bounded single-retry token refresh on `401 Unauthorized` responses.
- Strict Sign-In-With-ChatGPT (SIWC) request policy enforcement (`system` -> `developer`, local function tools -> `additional_tools`).

## Configuration

1. Enable this mod in **Mods**.
2. Open **Settings > Mods > OpenAI OAuth** (or select **OpenAI** in **Assistants > Preset > Authentication**) and sign in with your ChatGPT account.

## Adding Other OAuth Providers & Extensibility

This mod focuses strictly on OpenAI/ChatGPT OAuth and does not currently expose cross-mod extension points. Everywhere's host authentication infrastructure (`Everywhere.Authentication`, `IAuthenticationProvider`, and `IAccountModelCatalogProvider`) is designed so each third-party OAuth provider can live cleanly in its own standalone mod.

If a future mod explicitly needs to extend this mod or share higher-level OAuth/OIDC building blocks, please reach out to the **Everywhere** developers (e.g., via [GitHub Discussions](https://github.com/Sylinko/Everywhere/discussions) or [Issues](https://github.com/Sylinko/Everywhere/issues)) so we can evaluate exposing shared abstractions or extension points cleanly.
