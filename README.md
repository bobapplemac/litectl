# litectl

A keyboard-first console for LiteLLM. Find one model, compare providers, register the route you want and keep its advertised metadata current.

## Quick start

On **Linux x64 or ARM64** with glibc, run as the user who will manage LiteLLM. The same command works from a root login or a regular account. Only regular accounts need sudo for installation and updates.

```sh
curl -fsSL https://raw.githubusercontent.com/bobapplemac/litectl/main/install.sh | bash
litectl
```

The account running Bash owns the private settings and data and runs any scheduled sync. On a root-only server, run the command directly as root. To install for another account from root, replace `| bash` with `| bash -s -- --user USER`. Use that account for the console and updates. Reinstalling preserves the original owner and refuses account changes.

Choose **Browse public catalogs** to explore without a key, or **Connect to LiteLLM** to configure your gateway. Opening the console never starts a sync.

To install the latest stable release later, run `litectl update`. Use `litectl update --check` to check without installing.

The installer verifies release checksums and installs under `/opt/litectl` with a link in `/usr/local/bin`. Piping to Bash trusts the current script on GitHub’s `main` branch. [Inspect the script first](docs/DEVELOPMENT.md#bootstrap-after-publication) or [review the release assets](https://github.com/bobapplemac/litectl/releases/latest).

You’ll need Bash, curl, Python 3, coreutils, util-linux and [native runtime libraries](docs/DEVELOPMENT.md#standalone-development-builds). The .NET SDK is only needed to [build from source](docs/DEVELOPMENT.md).

## What it manages

- OpenRouter, Openference, AI/ML API and OpenUncensored are built in. Add a compatible provider with a [JSON or JSONC file](docs/PROVIDERS.md).
- LiteLLM keeps provider credentials. Connect by existing credential name or enter a new API key in a masked prompt. Local settings can hold a dedicated management key or an environment reference.
- Compare offerings by price, context, tools, vision and reasoning. Choose a specific OpenRouter route such as Default, Floor or Nitro. Missing evidence stays unknown.
- [models.dev](https://models.dev/) supplies shared lowercase IDs and display titles. For example, OpenCode can show `litellm/openrouter/deepseek/deepseek-v4.1-flash-1017:floor`. OpenCode supplies the first component. LiteLLM keeps the exact provider route separately.
- Add a model from the catalog or work directly with an existing LiteLLM deployment. **Supported deployments sync by default**, including ones added through the LiteLLM UI. Choose **Exclude from sync** for manual control. Ordinary sync preserves public aliases.
- Review canonical names and aliases separately. You can remove any visible database deployment by ID after confirmation, including excluded and unsupported models.
- Optional cron runs the same executable. There is no resident worker or container dependency.

## Navigation

| Key | Action |
| --- | --- |
| Tab / Shift+Tab | Switch between Models, Catalog, Providers and Settings |
| Up / Down / Enter | Move and open |
| 1–9, 0 | Open a visible choice in a single-choice menu of up to ten items. 0 selects the tenth. |
| / | Search a menu. In a results list just type, including digits and spaces. |
| F2 / F3 / F4 in Catalog | Sort, filter or refresh. Enter opens details or compares multiple offerings. |
| F2 / F3 / F4 in View models | Sort, filter or select models for sync |
| Space / Ctrl+A / Enter in batch selection | Toggle one row, toggle all matches, review the selection |
| PgUp / PgDn | Scroll details or page through results |
| Left / Right, Home / End | Move within a field. Backspace and Delete edit at the cursor. |
| Esc | Clear a search, cancel an edit or go back. At a tab root, ask before quitting. |
| Ctrl+C | Ask before quitting from any screen. During an active operation, cancel the work safely. |

Breadcrumbs below the tabs show your path, such as `Models > All models > Ergo 1.0`. On narrow screens, `...` stands for earlier steps. Confirmations start on Cancel. Select the action and press Enter to approve it. Numeric shortcuts cannot confirm. Use a terminal of at least 80×24.

## Everyday use

With a gateway configured, litectl opens on **Models**. Press **1** to preview **Sync all models**. Review changes, select **Run sync** and press Enter. Opening the app never starts a sync.

Press **2** for **View models**. Type to search, press **F3** to filter by provider or status, or **F4** to select models for sync. Press **Enter** to preview your selection. Use **Catalog** to discover and add new models.

Use [**Settings → Naming**](docs/OPERATIONS.md#naming-preferences) to set a preferred lab across providers, edit a model or review uncertain names.

Under **Providers**, choose **Sync this provider** to preview one upstream. **Manage connection → Pause provider** also disables eligible serving deployments in LiteLLM, including models excluded from sync. [Review pause and resume behavior](docs/OPERATIONS.md#providers-and-availability) before confirming.

Choose **Settings → Synchronization → Automatic sync** for hourly, six-hour, twelve-hour, daily, weekly or custom cron schedules.

## Before managing an existing gateway

Read the [migration and operations guide](docs/OPERATIONS.md). Stop the old reconciler and review **Models → View models** before the next scheduled sync. Select any models you want to exclude. Back up settings and `data/` together. Exclusions are local. A fresh profile includes all eligible models. Review prices and limits in the dry run.

Under **Settings → Naming → Include lab in model path**, choose `openrouter/amazon/ergo-1.0` (default) or `openrouter/ergo-1.0`. Changing the setting online previews existing paths. Apply alias-only changes to all eligible deployments or a selection, save the setting alone, or cancel. Sync preserves existing paths. [OpenCode supplies the instance prefix](docs/OPERATIONS.md#multiple-litellm-instances).

Under **Settings → Naming → Provider suffix**, choose **Every model** (default) or **Duplicate titles only**. A full sync updates client labels such as `Ergo 1.0 · OpenRouter` without changing routing IDs.

**OpenCode and Paseo** · [Recommended OpenCode configuration](docs/OPERATIONS.md#recommended-opencode-2-configuration) · [Refresh stale model names after sync](docs/OPERATIONS.md#refresh-the-model-list-after-a-sync)

To trigger a background refresh on a workstation using the external LiteLLM plugin, create an empty OpenCode session with `opencode api POST /api/session -d "{}"`.

```sh
litectl doctor
litectl status
litectl sync --dry-run
litectl sync
litectl update --check
```

Sync, status and doctor accept `--json`. A partial sync returns a nonzero exit status. New configurations disable a model after its first qualifying absence following confirmed exact presence. Existing confirmation counts are respected. A confirmed OpenUncensored outage, expired free route or retirement can disable a model on the next sync. Sync can restore verified disappearance blocks across all four providers and confirmed OpenUncensored outage blocks. Choose **Manage model → Keep disabled** to retain a block. **Permanent removal for explicit retirement is opt-in and off by default.** [Review the sync policy](docs/OPERATIONS.md#authoritative-sync) before enabling cron.

For AI/ML API, OpenRouter and OpenUncensored, sync uses the highest published rate in each supported token category. These estimates can overstate costs and affect LiteLLM budgets. Check **Review pricing** in the preview.

## Reference

[CLI](docs/CLI.md) · [Settings example](examples/settings.toml) · [Provider reference](docs/PROVIDERS.md) · [Compatibility and test evidence](docs/COMPATIBILITY.md) · [Development and releases](docs/DEVELOPMENT.md) · [Specification](docs/SPEC.md)

[MIT](LICENSE) · [Dependency notices](NOTICE.md) · [Runtime notices](docs/runtime-notices.txt)
