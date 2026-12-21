# Migration and operations

## First run

Use a test gateway first. The management target tested for this beta was LiteLLM 1.112.2 with database models enabled and a loaded router. See the [operation-by-operation evidence](COMPATIBILITY.md). A never-initialized router returned HTTP 500 in the lab. Check LiteLLM's own health and initialization before retrying setup.

1. Back up the gateway using your normal LiteLLM procedure. Record important public aliases and client references. Stop any existing litellm-model-sync worker or overlapping scheduled sync. Keep it stopped while litectl manages those rows.
2. Open `litectl`. Choose **Connect to LiteLLM** and enter the gateway URL and a dedicated revocable management key. Enter checks inventory access before saving. Use HTTPS or an explicitly trusted private HTTP address. Do not use a master key. Each gateway change requires a new key selection.
3. Run `litectl doctor`. Check access to `GET /model/info`, targeted reads and named credential lookups. Permission for a concrete ID can differ from permission for a newly created one. Inventory is key-scoped. Provide full visibility of the global deployments you intend to manage. Verify write grants independently on a test target. Doctor never writes or sends inference.
4. Check **Providers**. A verified name establishes visibility of a named credential. It does not verify the key inside it. Associate a different primary name for new deployments if needed. Existing rows continue using the exact credential already bound to them.
5. Under **Deployments**, inspect **Unmanaged** rows. Preview one adoption first. For a batch, choose **Select deployments to adopt**, use Space and F2, and review every eligible row and skip. Adoption standardizes the public alias and display title in place. A renamed alias may break existing sessions, scripts, clients and key model lists. Billing fields may change.
6. Check the new alias, model ID, credential, capabilities, limits and rates. Run `litectl sync --dry-run`. Verify downstream discovery using an inference-scoped client key. Only then enable cron.

The predecessor's provider tag can help recognize a route. It conveys no ownership. Team rows, configuration-only deployments, ambiguous routes and generated models stay outside the writable scope. The console never accesses LiteLLM's database or internal encryption.

## Models and identities

Search matches canonical names, original IDs and published aliases. Selecting one result compares the providers serving it. Open an offering to see the complete upstream ID and evidence. `?` or `unknown` means the provider did not supply a usable value. The comparison view shows USD per million input and output tokens. Deployment fields use USD per token.

A model release, provider route and LiteLLM deployment ID have different jobs. For example, a `:floor` choice keeps its routing suffix on the exact OpenRouter request and on the public alias. A synthetic choice never inherits a base listing's prices, capabilities or absence history. Routers and rolling IDs have a separate list. Providers with different weights can share a lineage while retaining their own routes and labels.

Confirm or correct uncertain matches in the preview. For a manual identity, supply a lowercase `lab/model` and the complete display label, including any meaningful variant or revision. **Settings → Saved model identities** shows accepted associations. Registry disagreement requires a separate approved name migration. During a registry outage sync can still apply known metadata to the exact route. A Hugging Face lookup in offering details checks a specific declared repository and any reported base. A base repository alone establishes lineage.

## Authoritative sync

Known provider fields replace manual edits and restore cleared values. Zero, false and empty effort lists are meaningful. Unknown or invalid values preserve current fields. The confirmed display name is restored, while ordinary sync leaves the public alias, route and credentials alone. Conditional prices, incompatible pricing schedules and expired offers are reported rather than extrapolated. Combined context is the advertised context window. `max_input_tokens` carries that number for discovery. Output limits go to `max_output_tokens` and legacy `max_tokens`. Actual enforcement depends on the gateway and backend.

Use **Release management** before editing managed fields manually. Release retains the current deployment, alias, metadata, credential and block status. **Disconnect** releases all managed deployments for the provider and remembers the disconnection. Reconnecting never reclaims them. Credential updates show visible dependencies. Credential deletion remains gated because the pinned API cannot guarantee complete dependency coverage.

Only a committed sync advances an absence streak. Default policy is on with a threshold of two. First establish exact eligible presence on a complete fresh listing. Subsequent absences require unique raw IDs, matching total count, an explicit end marker, no positive HTTP Age, and an acceptable change in catalog size. A drop larger than the greater of one or 10% of the previous accepted count is rejected. An observed ineligible row resets the streak. Inconclusive reads cannot advance it. Among the built-ins only OpenRouter declares a completeness contract. Even there, cached or partial responses stay warning-only. A manually enabled row needs renewed exact presence. A returning model stays blocked until explicitly enabled. No automatic deletion.

## Storage, recovery and cron

A protected installation keeps `/opt/litectl/litectl` and the `/usr/local/bin/litectl` symlink outside runtime write access. The logical `/opt/litectl/settings.toml` symlink points into `data/` so an ordinary account can save it atomically. Run the console and cron as the designated account. In a portable build use the directory containing the executable. `--config /path/to/settings.toml` requires an existing file. Its directory determines the locations below, independently of the working directory.

| Path | Backup and permissions |
| --- | --- |
| `settings.toml` | Mode 0600. Keep literal management keys out of shell history. An environment reference such as `${LITELLM_MANAGEMENT_KEY}` remains unresolved on disk. |
| `providers/` | Back up your overrides. Treat files here as trusted configuration. |
| `data/` | Back up securely. Holds gateway-scoped JSON ownership, naming decisions, associations, pending writes and availability evidence. |
| `cache/` | Disposable. Contains approved catalog and naming data. Remove with the app stopped to force a cold refresh. |
| `logs/` | Optional rotated operational summaries. File logging defaults off. |

Pause cron and close active sessions before taking a consistent backup. Preserve permissions and the settings symlink or copy its target securely. Restore the same gateway's settings and data together. A corrupt or incompatible file prevents writes. If restoring is impossible, move the affected state file aside and adopt surviving deployments again. Never copy ownership between gateways.

After a timeout or interruption check `litectl status` and **Deployments → Review pending actions**. Compare the concrete ID, alias, credential and route with LiteLLM. Verify the approved result before resuming. An uncertain removal or key rotation requires independent review. A lost acknowledgement is never grounds to repeat the write. The console can relinquish local ownership without deleting a surviving deployment. A disappeared or conflicting target stays suspended even if that ID later returns.

A local lock prevents overlapping commits sharing a data directory. It cannot exclude changes from another machine or the LiteLLM GUI. LiteLLM's pinned API has no verified conditional PATCH. Avoid concurrent edits. Use one authoritative data directory per gateway. The installer coordinates binary replacement with local mutations. Restart an open console after an upgrade.

**Settings → Schedule and cron status** shows the account, command and current status. The default proposal is 03:00 daily in the host timezone. No job is installed until confirmed. Environment references for management and protected catalogs must be available in cron separately. Avoid secrets in the job. When crontab is unavailable, schedule the displayed command through your own scheduler.

```cron
0 3 * * * '/opt/litectl/litectl' sync --config '/opt/litectl/settings.toml'
```

Only the marked job for this executable and config is managed. A hand-written job is separate. Back it up before moving an installation.

## OpenCode discovery

Use an inference-scoped key, separate from the litectl management key. Configure [the LiteLLM plugin](https://github.com/yuseferi/opencode-litellm#configuration) with one provider pointing at the proxy. No per-model entries are needed. The instance ID supplies the first component. This example matches the tested OpenCode 2 setup.

```json
{
  "plugins": ["opencode-plugin-litellm@1.12.2"],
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

After changing an alias, update any key allowlist, selected defaults and references. Start a new session and run `opencode models --standalone` to check discovery. A cold first invocation may exit before the background refresh finishes. Invoke it again. Permission to read `/v1/model/info` and the plugin's name-formatting setting affect the displayed result.

If a warm cache still serves an old alias, close OpenCode sessions and move the plugin's cache aside. These commands use the tested Linux cache layout.

```sh
cache="${XDG_CACHE_HOME:-$HOME/.cache}/opencode-litellm"
if [ -d "$cache" ]; then mv "$cache" "$cache.backup.$(date +%s)"; fi
opencode models --standalone
opencode models --standalone
```

Check `litellm/<provider>/<lab>/<model>`, display name and context. Validate tools, effort levels, quotas and rates on your own authorized test endpoint before relying on them. [Client test details](COMPATIBILITY.md#integrated-beta-checks--2026-12-21) describe the isolated fixture and remaining limits.
