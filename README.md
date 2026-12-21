# litectl

A keyboard-first console for LiteLLM. Find one model, compare providers, register the route you want and keep its advertised metadata current.

## Try the beta

On Linux with the .NET 10 SDK, run from the checkout.

```sh
dotnet run --project src/Litectl.csproj
```

A self-contained review binary needs no SDK. Put it in its own writable directory and run `./litectl` as your normal user. Choose **Browse public catalogs** to try the console without a gateway. Search for `Qwen4 35` or a provider's exact model ID. Use **Work offline** to browse an existing cache.

**Release status** · Development builds report `dev`. No stable GitHub release is required for local testing. The [installer](install.sh) and `litectl update` require a release signing pin and signed assets. See [distribution](docs/DEVELOPMENT.md#distribution) before using the bootstrap path.

## What it manages

- OpenRouter, Openference, AI/ML API and OpenUncensored are built in. Add a compatible provider with a [JSON or JSONC file](docs/PROVIDERS.md).
- LiteLLM keeps provider credentials. Connect by existing credential name or enter a new API key in a masked prompt. Local settings can hold a dedicated management key or an environment reference.
- Compare offerings by price, context, tools, vision and reasoning. Choose a specific OpenRouter route such as Default, Floor or Nitro. Missing evidence stays unknown.
- [models.dev](https://models.dev/) supplies shared lowercase IDs and display titles. For example, OpenCode can show `litellm/openrouter/deepseek/deepseek-v4.1-flash-1017:floor`. OpenCode supplies the first component. LiteLLM keeps the exact provider route separately.
- Discover existing rows, preview adoption or add one offering. Only explicitly managed deployments participate in sync. Use **Release management** to take back manual control. A separate removal action targets one managed ID.
- Optional cron runs the same executable. There is no resident worker or container dependency.

## Navigation

| Key | Action |
| --- | --- |
| Tab / Shift+Tab | Switch between Models, Deployments, Providers and Settings |
| Up / Down / Enter | Move and open |
| 1–9 | Open a visible numbered choice |
| / | Search a menu. In a results list just type, including digits and spaces. |
| Space / F2 | Select rows and review a batch |
| PgUp / PgDn | Scroll details or page through results |
| Esc | Clear a search, cancel an edit or go back |
| Q / Ctrl+C | Quit at a top-level menu or cancel active work |

Confirmations start on Cancel. Select the action and press Enter to approve it. Numeric shortcuts cannot confirm. Use a terminal of at least 80×24.

## Before managing an existing gateway

Read the [migration and operations guide](docs/OPERATIONS.md). Stop the old reconciler before adopting its deployments. Review possible broken references and pricing changes. The beta uses **local ownership**. Back up settings and `data/` together. Losing that evidence requires fresh adoption.

```sh
litectl doctor
litectl status
litectl sync --dry-run
litectl sync
litectl update --check
```

Sync, status and doctor accept `--json`. A partial sync returns a nonzero exit status. The default absence policy requires prior exact presence and at least two independently verified complete absences. It never deletes a deployment or re-enables one automatically.

## Reference

[CLI](docs/CLI.md) · [Settings example](examples/settings.toml) · [Provider reference](docs/PROVIDERS.md) · [Compatibility and test evidence](docs/COMPATIBILITY.md) · [Development and releases](docs/DEVELOPMENT.md) · [Specification](SPEC.md)

[MIT](LICENSE) · [Dependency notices](NOTICE.md) · [Runtime notices](docs/runtime-notices.txt)
