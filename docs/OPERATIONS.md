# Migration and operations

## First run

Use a test gateway first. The management target tested for this release was LiteLLM 1.112.2 with database models enabled and a loaded router. See the [operation-by-operation evidence](COMPATIBILITY.md). A never-initialized router returned HTTP 500 in the lab. Check LiteLLM's own health and initialization before retrying setup.

1. Back up the gateway using your normal LiteLLM procedure. Record important public aliases and client references. Stop any existing litellm-model-sync worker or overlapping scheduled sync. Keep it stopped while litectl manages those rows.
2. Open `litectl`. Choose **Connect to LiteLLM** and enter the gateway URL and a dedicated revocable management key. Enter checks inventory access before saving. Use HTTPS or an explicitly trusted private HTTP address. Do not use a master key. Each gateway change requires a new key selection.
3. Run `litectl doctor`. Check access to `GET /model/info`, targeted reads and named credential lookups. Permission for a concrete ID can differ from permission for a newly created one. Inventory is key-scoped. Provide full visibility of the global deployments you intend to manage. Verify write grants independently on a test target. Doctor never writes or sends inference.
4. Check **Providers**. A verified name establishes visibility of a named credential. It does not verify the key inside it. Associate a different primary name for new deployments if needed. Existing rows continue using the exact credential already bound to them.
5. Open **Models → View models**. Every supported global database deployment is included by default, including those added through LiteLLM. Choose **Exclude from sync** on a row to keep its fields under manual control. The **F3 → Excluded from sync** filter helps you find it again.
6. Run `litectl sync --dry-run`. Check the target IDs, titles, limits, capabilities and rates. Ordinary sync keeps existing aliases. For optional renames choose **Manage model → Review name and alias** on a deployment or **Settings → Naming → Needs review → Review names in bulk** with Space and Enter. Renaming can break sessions, scripts and key allowlists. Verify downstream discovery using an inference-scoped key before enabling cron.

### Upgrading from the first beta

Pause scheduled sync while reviewing the change in scope. Back up settings and `data/` together. Version 1 state opens without a rewrite and retains saved decisions, associations, matching route history and interrupted operations. The next committed state change writes version 2. The previous release had no opt-out list. Its separate management step is gone. **Previously untracked or released routes are now included if supported.** Exclude any exceptions before the next real sync. Roll back the binary and its corresponding backup together.

The predecessor's provider tag is a routing hint. Conflicting, team, configuration-only and generated routes cannot receive automatic metadata changes. Unrecognized routes are visible. Failed inventory access is an error even on a brand new installation. The console never accesses LiteLLM's database or internal encryption.

## Models and identities

With a configured gateway, **Catalog** initially shows connected providers. Choose **F3 → Provider** to show all providers or one specific catalog. A hollow circle marks models without a connected offering and individual unconnected routes in Compare. Offline browsing still works with cached catalogs. Space or Enter toggles a checkbox. The count includes your search. Esc returns to results and **Reset filters** restores the defaults.

Open **Catalog** and start typing. F2 sorts by model, lab or provider count. F3 filters by lab, provider, capabilities, context, listed input price, connection or registration. Routers and rolling aliases have a dedicated filter. F4 refreshes catalogs. Hiding added models leaves alternative offerings available. In both Catalog and provider searches, model variants such as Uncensored and Thinking get their own rows. With one offering after filters, **[Enter] Details** opens it directly. With several, **[Enter] Compare** shows providers and options such as Free, TEE, Floor and Nitro. Esc returns to the previous screen with your search and selection intact. F2 cycles provider, input, output and context. A ✓ beside a catalog model means at least one offering in the current results is already in LiteLLM, including disabled models and sync exclusions. In Compare, ✓ identifies the exact routes. Offline browsing omits checkmarks. Open the offering to manage it or preview adding a new one. Search matches canonical names, original IDs and published aliases. Open an offering to see the complete upstream ID and evidence. `?` or `unknown` means the provider did not supply a usable value. The comparison view shows USD per million input and output tokens. Deployment fields use USD per token.

Browsing a provider or filtering Catalog to one provider replaces the provider count with context, input and output. F2 cycles through model, lab (when visible), largest context, lowest input and lowest output. Rows show the default listed offering when available, otherwise the first matching published option. Enter compares the exact options. Prices are USD per million tokens. `*` marks variable list prices, `~` marks highest published estimates and `—` means unknown. OpenUncensored and OpenRouter backend prices can differ from the listing. Open a row for the detailed check.

A model release, provider route and LiteLLM deployment ID have different jobs. For example, a `:floor` choice keeps its routing suffix on the exact OpenRouter request and on the public alias. A synthetic choice never inherits a base listing's prices, capabilities or absence history. Routers and rolling IDs have a separate list. Providers with different weights can share a lineage while retaining their own routes and labels.

### Naming preferences

**Settings → Naming** shows exceptions for this gateway. Routine matches stay out of the list.

- **Include lab in model path** defaults to on. Turn it off (`include_lab = false` under `[naming]`) for aliases like `openrouter/ergo-1.0`. This leaves the upstream route, internal lab, title and variants intact. Dynamic routes keep their namespace. Changing this option online previews both directions. Review old → new paths with PgUp/PgDn. Choose **Apply to all eligible deployments**, **Select individual deployments**, **Save setting only** or **Cancel**. Offline you can save the preference alone. Choose **Review existing model paths** to migrate later.
  - Only included deployments with a known identity and matching path qualify. Sync or review unknown names first. Custom paths and collisions are skipped. Only `model_name` is sent to LiteLLM. Old client references may break.
  - Combined changes save the preference after all selected aliases verify. If interrupted, verified changes remain. Check pending actions and preview again before retrying.
- **Lab mappings** replace the lab in proposed aliases across providers. For example, map both `zhipuai` and `zai-org` to `z-ai`. New releases and variants inherit those rules. Titles and upstream requests stay intact. Map directly to the preferred lab. Chains and cycles are rejected.
- **Model overrides** lists corrections for specific releases. Edit a deployed model here or choose **Manage model → Review name and alias** on its deployment. A correction can carry across providers for an unambiguous full canonical ID. Inferred matches stay specific to the route. Forgetting a correction leaves the current deployment untouched.
- **Needs review** checks included deployments against the available catalogs for uncertain matches, disagreements and alias collisions. Choose **Review names in bulk** here to select models with Space and preview with Enter.

When editing a lab in **Edit lab, model and title**, choose whether the change applies to that model alone or establishes a lab mapping. Keep variant suffixes and revisions in the model ID. Enter the title without the automatic provider suffix.

Saving a lab mapping is a local preference. If existing renames are available, choose **Save only** to keep current aliases or **Save and review** to inspect a separate rename confirmation. Cancelling that confirmation retains the mapping. Existing aliases only change after approval. Rename previews can also contain metadata and price changes. Verify client references after renaming.

During a registry outage sync can still apply known metadata to the exact route. A Hugging Face lookup in offering details checks a specific declared repository and any reported base. A base repository alone establishes lineage.

## Providers and availability

Choose **Providers → Add provider**, select the provider and enter the API key. Enter saves it to LiteLLM under the default credential name. Esc cancels. If existing deployments reference that name, review them before continuing. In the picker, F2 links a differently named LiteLLM credential and F3 browses a provider without connecting it.

**Connected** means LiteLLM recognizes the credential name. Inference has not been tested. Use **Update API key** to review the impact of key rotation, or **Advanced** to link an existing name for new models and inspect dependencies. Check permissions if the credential cannot be read.

**Sync models** reads fresh inventory and previews only eligible deployments from that provider. It respects sync exclusions and has the same confirmation and absence checks as full sync.

**Pause provider** affects all clients using the listed deployments. Review the preview before confirming.

- Pausing stops local sync and new registrations, resets absence counts and disables the listed enabled deployments in LiteLLM. This explicit action includes models excluded from sync. Credentials, aliases and exclusions are retained.
- The preview is limited to visible, recognized, writable routes. Other deployments sharing an alias may keep serving. Models added outside litectl during a pause are not automatically blocked. Review **Finish pausing models** when needed.
- **Resume provider** offers to enable only previously enabled routes litectl blocked for this pause. It retains pre-existing blocks. Changed or missing routes are skipped and their pause records released after confirmation. Check these manually. LiteLLM cannot distinguish another operator reapplying an identical block to the same row.
- Changes are verified per deployment. An interrupted operation can leave some routes still serving while sync stays paused. Review pending actions under Models, then finish pausing or resume. Back up the local state to preserve the record of which deployments to restore. Earlier local-only disconnects never claim existing blocks.

## Comparing deployment names

Open **Models → View models** or a filtered list to compare the stored LiteLLM display name and public model path. Missing titles appear as `(no display name)`. The path is the LiteLLM alias, without the OpenCode instance prefix. Type to search either value. On narrow terminals the path appears below the title. A long row expands when highlighted.

Press **F2** to cycle through display name (default), model path and status. The selection and search stay in place. Status sorting puts exceptions first. Ordinary included rows have no badge. The summary includes disabled models that still participate in metadata sync. Press **F3** to filter by provider or status. Choose **All models** to clear that filter. Type to search within the list.

Press **F4** to select models for sync. Space toggles the highlighted model. Ctrl+A toggles all eligible matches. A dash marks models outside sync. The selection count includes hidden rows. Enter previews the entire selection. Esc leaves selection mode and preserves your search, filter and sort order. F2 still sorts in selection mode.

Separate naming and migration lists have no numbered shortcuts. Use Up/Down to move, Space to toggle a row and Enter (or F2) to review. Type **/** to filter. Ctrl+A selects all matching rows, or clears them when all matching rows are selected. Hidden selections stay selected.

## Authoritative sync

On a configured installation, press **1** on launch to preview **Sync all models**. This checks eligible deployments using fresh inventory, including those added outside litectl. Choose **Run sync** to apply verified changes or Esc to cancel. Use **F4** in **View models** for a subset. Under **View models**, open a model for sync controls, **Technical details** for IDs and metadata, or **Manage model** for naming, availability and removal.

The **Provider suffix** option in **Settings → Naming** controls LiteLLM display names. In the TOML `[sync]` section, `provider_suffix = "always"` adds the provider to every resolved title, for example `Ergo 1.0 · OpenRouter`. Use `provider_suffix = "duplicates"` to label only repeated titles. Case and surrounding whitespace are ignored. Variant labels count, so `Ergo 1.0 (Free)` is distinct from `Ergo 1.0`.

The comparison includes visible deployments outside the selection, including excluded rows. Only selected, eligible rows change. After adding or removing models or changing the setting, preview a full sync to see which other labels will change.

Known provider fields replace manual edits and restore cleared values. Zero, false and empty effort lists are meaningful. Unknown or invalid values preserve current fields. The confirmed display name is restored, while ordinary sync leaves the public alias, route and credentials alone. Unknown prices never imply free service. Combined context is the advertised context window. `max_input_tokens` carries that number for discovery. Output limits go to `max_output_tokens` and legacy `max_tokens`. Actual enforcement depends on the gateway and backend.

### Credential labels

New built-in deployments keep the upstream model ID intact and specify the adapter separately in `litellm_params.custom_llm_provider`. The adapters are `aiml`, `openrouter` and `custom_openai` for both compatible providers. Sync preserves previously prefixed routes.

In LiteLLM use AI/ML API and OpenRouter for their native credentials. For Openference and OpenUncensored choose **OpenAI-Compatible Chat Completions** when adding credentials manually. litectl selects this automatically for new credentials on both providers. Keep the credential names `openference` and `openuncensored`. Their litectl routes use `custom_openai` and each provider’s own API base. Existing working credentials can stay as they are.

### Prices and notices

AI/ML API estimates include scheduled and tiered text rates. Reasoning counts toward output. Separate tool calls, batch rates and non-text charges are outside the estimate. Provider-reported billing can differ from the listed fallback.

Sync shows changed fields, failures, disables and permanent removals first. Select **Review pricing**, **Review expirations** or **Review notices** when present. Enter opens the selected row. Esc returns to the same preview.

The catalog price filter uses listing data before detailed comparison. OpenRouter and OpenUncensored comparisons request exact endpoint data. A tilde marks the highest published estimate per million tokens. Sync writes independent maxima for input, output and supported published cache prices. OpenRouter includes endpoint tiers and time windows. OpenUncensored reports backend prices per million tokens. The most expensive input and output can come from different providers. A synthetic variant never inherits its base model's prices. These figures can overstate spend and affect LiteLLM budget enforcement. They cannot guarantee a ceiling for additional fees, unreported costs or future changes.

Incomplete endpoint evidence leaves existing rates unchanged and flags unverified prices. Review any existing overrides before relying on them. Clearing an explicit rate can expose a LiteLLM default or zero, so expiry alone never sends null or zero. [See the isolated price test](COMPATIBILITY.md#endpoint-pricing-and-clearing).

### Availability

**Exclude from sync** and **Include in sync** update the local preference for that deployment ID. They leave LiteLLM unchanged and clear absence evidence. Inclusion takes effect at the next sync. Credential updates show visible dependencies. Credential deletion remains gated because the pinned API cannot guarantee complete dependency coverage.

**Manage model → Remove model** permanently deletes one database deployment. Open it from **Models → View models** and check the exact ID, alias, route, named credential and visible siblings before confirming. This also works for unsupported, excluded and paused providers. A team route or router may affect other clients or access rules. The gateway must grant deletion and subsequent read access. For configuration-only models edit LiteLLM's source configuration. Scheduled and manual sync can remove explicitly retired models only under the opt-in setting below.

Only a committed sync advances an absence streak. New configurations default to one confirmed absence. Change **Settings → Synchronization → Missing confirmations** to require more. Existing counts are preserved. First establish exact eligible presence on a complete fresh listing. Subsequent absences require unique raw IDs, no pagination signals, no positive HTTP Age, and an acceptable change in catalog size. A drop larger than the greater of one or 10% of the previous accepted count is rejected. An observed ineligible row resets the streak. Inconclusive reads cannot advance it. OpenRouter also requires a matching total count and an explicit end marker. Openference, OpenUncensored and AI/ML API (chat scope) publish single-page lists without totals. Sync rejects unexpected response formats, but a small silent omission can look like a disappearance. Increase confirmations if you prefer to wait. A manually enabled row needs renewed exact presence. Sync restores only a model it verifiably disabled for disappearance when the same eligible route returns in a qualifying catalog. OpenUncensored must also confirm an online backend. Use **Keep disabled** to opt out. Manual blocks, older blocks without recovery evidence and expiry blocks stay disabled.

For a fresh exact listing, a past retirement date, OpenRouter expiration or expired Openference free route triggers disabling on the next sync when enabled. Date-only deadlines include the full UTC day. A failed catalog read, temporary backend outage or a paid model losing a promotion cannot establish retirement.

**Settings → Synchronization → Remove explicitly retired models** is off by default. Enabling it also enables permanent removal during cron runs. Only a past explicit retirement field (currently Openference `retires_on`, or a trusted definition’s `retirementPath`) qualifies. A missing entry, OpenRouter `expiration_date`, or `free_until` never qualifies. This preference is independent of automatic disabling. Preview with `litectl sync --dry-run` before enabling a schedule. Exclude any models you want to keep. Removed IDs cannot be restored by litectl.

## Portable JSON backup

Backup and restore are CLI-only. Use a new filename in a private directory.

```sh
litectl backup ~/litectl.json
# On the destination, after transferring the file securely
chmod 600 ~/litectl.json
litectl restore ~/litectl.json --dry-run
litectl restore ~/litectl.json
litectl doctor
litectl sync --dry-run
```

The single plaintext JSON file contains the active gateway’s settings, local state, recent runs, view preferences and custom JSON/JSONC provider definitions. A literal management key travels with it. Environment references remain references. Provision those variables on the new host. LiteLLM retains deployed models and provider credentials. The executable, caches, logs and host cron entries stay behind.

Close other sessions and pause scheduled sync before moving hosts. Keep the same gateway URL. Restore into an unconfigured profile or the same gateway. Use only trusted backups. The preview shows the target, provider replacement and retirement policy. Type `restore` at the prompt to apply. A busy profile or a change since preview stops the operation. Restore saves a private previous-profile JSON under `data/backups/`. The replacement uses atomic writes per file. After an interruption, keep cron off and review the recovery file before proceeding. Keep or securely remove old backups according to your retention needs.

Review the dry run before enabling automatic sync on exactly one host. If you are leaving the old installation in place, leave its job disabled.

## Storage, recovery and cron

A protected installation keeps `/opt/litectl/litectl` and the `/usr/local/bin/litectl` symlink outside runtime write access. The logical `/opt/litectl/settings.toml` symlink points into `data/` so an ordinary account can save it atomically. Run the console and cron as the designated account. In a portable build use the directory containing the executable. `--config /path/to/settings.toml` requires an existing file. Its directory determines the locations below, independently of the working directory.

| Path | Backup and permissions |
| --- | --- |
| `settings.toml` | Mode 0600. Keep literal management keys out of shell history. An environment reference such as `${LITELLM_MANAGEMENT_KEY}` remains unresolved on disk. |
| `providers/` | Back up your overrides. Treat files here as trusted configuration. |
| `data/` | Back up securely. Holds gateway-scoped exclusions, sync history, naming decisions, associations, pending writes and availability evidence. |
| `cache/` | Disposable. Contains approved catalog and naming data. Remove with the app stopped to force a cold refresh. |
| `logs/` | Optional rotated operational summaries. File logging defaults off. |

Pause cron and close active sessions before taking a consistent backup. Preserve permissions and the settings symlink or copy its target securely. Restore the same gateway's settings and data together. A corrupt or incompatible file prevents writes. A missing file means a new configuration without exclusions. Keep scheduled jobs paused until you have restored the backup or recreated the exclusions and reviewed `sync --dry-run`. Never copy a state file between gateways.

After a timeout or interruption check `litectl status` and **Models → Review issues → Review pending actions**. Compare the concrete ID, alias, credential and route with LiteLLM. Verify the approved result before resuming. An uncertain removal or key rotation requires independent review. A lost acknowledgement is never grounds to repeat the write. Clearing an unresolved action locally never deletes a deployment. A visible survivor stays excluded until explicitly included. A disappeared or conflicting target with history remains suspended for review.

A local lock prevents overlapping commits sharing a data directory. It cannot exclude changes from another machine or the LiteLLM GUI. LiteLLM's pinned API has no verified conditional PATCH. Avoid concurrent edits. Use one authoritative data directory per gateway. The installer coordinates binary replacement with local mutations. Restart an open console after an upgrade.

**Settings → Synchronization → Automatic sync** checks this account’s actual crontab. The parent view shows saved preferences. **Change schedule** offers hourly, every 6 or 12 hours starting at midnight, daily at a local time, weekly by day and time, or a custom five-field cron expression. Enter times as `HH:mm`. Confirming a schedule enables the job. **Technical details** shows the command and account. If crontab access fails, **Preview schedule** displays a manual command without saving changes.

**Settings → LiteLLM connection** lets you test access or rotate the management key without changing the gateway. **Maintenance** contains diagnostics, cache controls and resolved paths. In **Appearance**, use arrows to preview, Enter to save and Esc to cancel. **About and updates** shows version information and automatic check preferences.

The landing screen shows the next expected run in the host timezone. The scheduler owns clock changes. A warning appears after a 15-minute grace period without a recorded successful scheduled run. New jobs use `LITECTL_SCHEDULED=1` to identify cron runs. Existing jobs remain valid and use full sync success as a fallback until you resave the schedule. Custom unmarked jobs cannot be identified automatically.

**Models → Sync history** shows the last 30 committed attempts for this gateway, with details for up to 100 changes or failures per attempt. Previews do not create entries. Auto-disabled models show Outage, Missing or Expired. Use the model detail screen to preview availability or choose **Keep disabled** for an outage or missing model.

Press **F5** on a model or offering to send the alias to a terminal that accepts OSC 52. Terminals may ignore clipboard requests. For a new offering this is the proposed alias. The application cannot confirm clipboard receipt. **Settings → About and updates** can fetch release notes before an explicit install.

The default proposal is 03:00 daily in the host timezone. No job is installed until confirmed. Environment references for management and protected catalogs must be available in cron separately. Avoid secrets in the job. When crontab is unavailable, schedule the displayed command through your own scheduler.

```cron
0 3 * * * LITECTL_SCHEDULED=1 '/opt/litectl/litectl' sync --config '/opt/litectl/settings.toml'
```

Only the marked job for this executable and config is managed. A hand-written job is separate. Back it up before moving an installation.

## Removing an installation

Disable automatic sync for the runtime user, close litectl and save the backup outside the install directory. Verify that `readlink /usr/local/bin/litectl` points to `/opt/litectl/litectl`. As root unlink only that link and move `/opt/litectl` to a protected location. Delete the saved installation only when its local data is no longer needed. LiteLLM models and credentials remain on the gateway.

## OpenCode discovery

### OpenUncensored

Tool requests prefer capable hosts. litectl advertises tools and tool choice when at least one configured host supports tools, and streaming when at least one supports streaming. An offline host retains its declared capabilities. The Thinking variant declares reasoning with no effort choices.

When automatic disabling is on, the next sync blocks a route if both fresh catalog and detail responses mark it unavailable and all configured hosts are offline. Degraded hosts, failed requests and partial outages do not qualify. A block is independent of metadata changes, which resume on the next sync. Outages never trigger removal. When both fresh responses report availability with a configured online host, sync re-enables only the unchanged deployment it blocked for that outage. The same automatic disabling switch controls recovery. Provider pauses and sync exclusions prevent recovery. Excluding the model drops local ownership. Legacy automatic blocks stay manual unless individually verified and migrated.

To retain an outage or disappearance block use **Models → View models → select the model → Keep disabled**. This clears local recovery ownership while keeping metadata sync active. Use **Enable** to restore service yourself. LiteLLM cannot distinguish a repeated disable of an already disabled deployment, or an intervening enable and disable between observations. Use **Keep disabled** in litectl for that case. Refresh client discovery after availability changes.

### Request parameters

Under **Settings → Synchronization**, **Expose temperature** defaults to Off (`sync.expose_temperature = false`). Turning it on allows temperature only where the upstream advertises it and thinking is not mandatory. Run sync after changing the setting and refresh each client’s model list.

Registration and sync replace the entire `model_info.supported_openai_params` list for exact offerings. OpenRouter supplies parameter names, AI/ML API supplies capabilities and per-model chat request schemas and Openference supplies tool and effort information. Unadvertised or withdrawn entries disappear, including manual and inferred values. An explicit empty list suppresses LiteLLM guesses when a valid offering has no mapped parameters. A failed catalog request, invalid parameter data or missing exact offering leaves the previous list intact. Check **Models → View models → Technical details** for the stored list.

Openference lists reasoning intensity separately from the option to turn thinking off. For verified exact routes, litectl adds `none` to the published effort choices. This lets OpenCode disable thinking without changing the model default. New variants need independent verification. An unexpected reasoning format suspends the extra choice.

AI/ML API publishes a separate Chat Completions schema for each model. On comparison, registration and sync, litectl requests only the relevant public schemas. It adds recognized parameters common to the request alternatives and combines advertised top-level effort choices for the same exact model. A valid schema with no selector clears stale choices. If the schema cannot be verified, existing parameter and effort lists are preserved and a warning appears. The provider may implement multiple choices as aliases. No paid inference runs during sync.

The external plugin exposes temperature when LiteLLM lists it. This flag tells OpenCode it can send the argument. It does not set a temperature or guarantee that every reasoning mode uses it. Other request parameters may have no separate OpenCode flag.

### Recommended OpenCode 2 configuration

Already configured? [Refresh the model list after a sync](#refresh-the-model-list-after-a-sync).

If the selector shows `openrouter/lab/model` instead of a title, check the resolved OpenCode provider first. LiteLLM publishes the route as `model_name` and the title as `model_info.display_name`. The [built-in LiteLLM provider in OpenCode 2.6.6](https://github.com/anomalyco/opencode/blob/v2.6.6/packages/core/src/plugin/provider/litellm.ts#L356-L381) assigns the ID as the name. It can override the [external LiteLLM plugin](https://github.com/yuseferi/opencode-litellm#configuration), even when the plugin cache has correct titles.

If you already use the external plugin on this version, insert `"-opencode.provider.litellm"` before it in your existing `plugins` array. Keep your external plugin entry, its version, other plugins, environment variables and provider settings. Use the config loaded by the OpenCode process serving the client. See [OpenCode plugin settings](https://opencode.ai/docs/plugins/). The directive disables the built-in only. Do not disable the built-in without configuring another LiteLLM provider.

To try this in one terminal when the external plugin is already configured, run the command below and open `/models`. It starts a private OpenCode server for that session. It leaves shared services and configuration files alone. If you already supply `OPENCODE_CONFIG_CONTENT`, merge the directive into it for the test.

```sh
OPENCODE_CONFIG_CONTENT='{"plugins":["-opencode.provider.litellm"]}' opencode --standalone
```

For a new setup, use an inference-scoped key separate from the litectl management key. No per-model entries are needed. The instance ID supplies the first component. Merge this example into your OpenCode configuration, replace the gateway URL and set `LITELLM_API_KEY` in the environment of the OpenCode server.

```json
{
  "plugins": ["-opencode.provider.litellm", "opencode-plugin-litellm@1.12.2"],
  "providers": {
    "litellm": {
      "name": "LiteLLM",
      "package": "@opencode/ai/providers/openai-compatible",
      "settings": {
        "baseURL": "https://gateway.example.org/v1",
        "apiKey": "{env:LITELLM_API_KEY}"
      }
    }
  }
}
```

After saving, restart the affected OpenCode process when it is safe to interrupt its work. For [Paseo](https://paseo.sh/docs/providers/opencode.md), check which OpenCode installation and configuration its agent uses. Changing a client setting requires no gateway renames.

1. Verify the client key can read `/v1/model/info`. Compare `model_name` and `model_info.display_name` for one row without logging the whole response.
2. Run `opencode models --standalone` to warm discovery. A cold run may return before the background refresh finishes. The command lists IDs, so seeing a route here is expected.
3. Open the OpenCode model selector. Verify the human title and the preserved `litellm/<provider>/<lab>/<model>` ID. If examining the server API, compare the resolved `name` and `id` under `/api/model`. A correct cache alone does not prove what the client displays.
4. If a public alias actually changed, update client defaults and any allowlists. Verify context, effort choices, rates and tools before relying on them. See [client test results](COMPATIBILITY.md#opencode-display-names).

### Multiple LiteLLM instances

The key inside OpenCode’s `providers` object supplies the first path component. The `name` field controls the visible provider label. With the [external LiteLLM plugin](https://github.com/yuseferi/opencode-litellm#splitting-one-proxy-into-multiple-providers-includemodels--excludemodels), IDs beginning with `litellm-` are discovered automatically. For a custom ID such as `work`, set `litellm` to `true` in that provider’s `settings`.

Keep the plugin configuration above. Give each gateway its own provider entry and inference key. Preserve the existing `litellm` ID if clients already reference it. This example illustrates two new IDs.

```json
{
  "providers": {
    "litellm-dev": {
      "name": "Development",
      "package": "@opencode/ai/providers/openai-compatible",
      "settings": {
        "baseURL": "https://dev.example.org/v1",
        "apiKey": "{env:LITELLM_DEV_API_KEY}"
      }
    },
    "litellm-prod": {
      "name": "Production",
      "package": "@opencode/ai/providers/openai-compatible",
      "settings": {
        "baseURL": "https://prod.example.org/v1",
        "apiKey": "{env:LITELLM_PROD_API_KEY}"
      }
    }
  }
}
```

With labs enabled the development model ID is `litellm-dev/openrouter/amazon/ergo-1.0`. With a shortened LiteLLM alias it becomes `litellm-dev/openrouter/ergo-1.0`. Changing the OpenCode ID affects references on that client. Changing the LiteLLM alias affects all clients of the gateway.

### Refresh the model list after a sync

If OpenCode still shows old names after `litectl sync`, start a new conversation or run this command on the affected workstation. It targets the local shared OpenCode service.

```sh
opencode api POST /api/session -d "{}"
```

This creates an empty session that can appear in your session list. It sends no prompt. The [external LiteLLM plugin](https://github.com/yuseferi/opencode-litellm) checks for changes in the background when a session is created. Wait a few seconds, then reopen `/models` and check a title such as `Ergo 1.0 · OpenRouter`.

The plugin limits these checks to once every five minutes. If it just checked, wait five minutes and try again. Each OpenCode server refreshes independently. For a standalone session, start a new conversation in that instance.

### Optionally hide OpenCode’s free models

To hide OpenCode’s built-in Free section on a workstation, run this when it is safe to restart the shared service.

```sh
opencode service set env OPENCODE_DISABLE_FREE_MODELS 1
```

This [OpenCode setting](https://opencode.ai/docs/models/#free-models) also prevents direct selection of those built-in models. LiteLLM offerings labeled Free remain available. Standalone processes need the same environment variable set separately.
