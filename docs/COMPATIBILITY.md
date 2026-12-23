# Compatibility and verification

## Supported surface

Use Linux x64 or ARM64 with glibc. The self-contained build uses invariant globalization. See [runtime requirements](DEVELOPMENT.md#standalone-development-builds) and [operational limits](OPERATIONS.md#authoritative-sync). Run `litectl doctor` to check read access on a specific gateway. Write and inference grants require separate evidence.

## Management contracts

The table records the tested baseline. Permission names and response shapes may vary by deployment.

Disposable, single-instance LiteLLM 1.112.2 (official AMD64 image at `sha256:3c608333c550304e7fbfa2bcfc0cb9d6a901bba99d9b797d0ea1e3dcb268ed6f`) with database models enabled, temporary PostgreSQL 16.11 and internal networking. Version checked via OpenAPI. Examined the installed [management handlers](https://github.com/BerriAI/litellm/blob/9188ff7f8306f9be0ccf5f70fd6481d4c80c19ac/litellm/proxy/management_endpoints/model_management_endpoints.py) and [credential handlers](https://github.com/BerriAI/litellm/blob/9188ff7f8306f9be0ccf5f70fd6481d4c80c19ac/litellm/proxy/credential_endpoints/endpoints.py). Synthetic lab administration bootstrapped a separate admin-owned virtual key. All contract probes below used that virtual key. No production credentials, inference or shared database.

| Action | Needed access and observed behavior |
| --- | --- |
| Discover | GET `/model/info` returned a key-scoped data array. `?litellm_model_id=…` selected a single ID. A never-initialized router returned HTTP 500. Do not interpret arbitrary errors as empty inventory. |
| Credentials | GET `/credentials` and `/credentials/by_name/{name}` returned names and masked values. POST `/credentials` with name, provider info and API key succeeded. PATCH `/credentials/{name}` with empty credential_info and new credential_values.api_key preserved provider info. A masked read cannot verify the new secret or inference. |
| Register | POST `/model/new` accepted a supplied model_info.id, named reference, bare model and custom_llm_provider. Inventory preserved the exact model including whitespace. New IDs may require new grants. |
| Rename, sync | PATCH `/model/{id}/update` with model_name, model_info including the same ID and a narrow litellm_params pricing delta renamed an individual global row in place. Display name, false vision and explicit zero input rate survived. Credential, base, model and unrelated custom metadata were preserved. Recheck and verify each write. |
| Sync exclusions | A nested marker persisted after a null PATCH. Keep opt-outs in local JSON keyed by gateway and deployment ID. Provider tags can help identify a route. No enrollment marker is needed. |
| Block | PATCH the same concrete route with a top-level blocked boolean. Targeted read reflects model_info.blocked, verified both directions. Only recover verified outage or disappearance blocks automatically. |
| Remove | POST `/model/delete` with the exact id returned a success message naming the ID. GET for the deleted ID returned 400, the sibling under the same alias, an unrelated row and the named credential survived. Verify inventory and response together. |
| Delete credential | DELETE `/credentials/{name}` returned success then by-name GET returned 404 in the disposable lab. Even the paginated `/v2/model/info` view with team inclusion only describes loaded deployments. No proof of complete dependency coverage was established. Keep deletion unavailable when coverage is uncertain. |

Use a dedicated revocable management identity. Test concrete grants on the intended version. A successful read never establishes mutation permission. Earlier tests with `litellm-model-sync` documented path grants covering more than one method, additional rights needed for credential enumeration, and no effective conditional PATCH. A local lock cannot exclude GUI changes during a server write. Automatic metadata and availability updates are limited to recognized global database deployments. Explicit removal uses the [database ID endpoint](https://github.com/BerriAI/litellm/blob/9188ff7f8306f9be0ccf5f70fd6481d4c80c19ac/litellm/proxy/management_endpoints/model_management_endpoints.py#L3054-L3175) independently of provider support. Scope and permission still apply.

## Historical verification

The following observations describe specific lab runs, fixtures and client versions. Consult the [current operations guide](OPERATIONS.md) for present behavior.

### Catalog evidence

Read public manifests' endpoints with an identifying user agent. [OpenRouter](https://openrouter.ai/api/v1/models) returned 480 raw rows, total_count 480 and null links.next. The sampled response had positive Age despite no-cache, so that fetch cannot count toward a block. Only fresh unfiltered responses passing all guards qualify. [Openference](https://api.openference.com/v1/models) returned 69, [AI/ML API](https://api.aimlapi.com/v1/models?type=openai%2Fchat-completions&include=modalities,capabilities) 352, [OpenUncensored](https://api.openuncensored.com/v1/models) 68. Those three lacked total counts and were warning-only in the original checks. See the updated policy below. Counts can change. [models.dev](https://models.dev/catalog.json) supplies identity evidence only.

### Second beta checks · 2026-12-22

An isolated LiteLLM 1.112.2 process with temporary PostgreSQL data served an existing configuration row and two database deployments with the same public alias. A dedicated temporary virtual key exercised the console and CLI. An external provider manifest directed the catalog to a loopback fixture. No paid inference was involved.

- With no prior state, preview and sync selected the supported deployment. Its alias and unrelated metadata survived. The other database deployment was unsupported. A second committed sync was unchanged.
- The terminal console registered an additional offering with the exact ID, title and named credential. In-place lab editing, confirmed renaming, a subsequent no-op and restoring a manually edited display title were tested with the self-contained build.
- The terminal console excluded the supported row, a separate CLI invocation skipped it and explicit inclusion restored sync. Removing the unsupported row through the console left the same-alias sibling and named credential available. Team public aliases and restricted lookup are covered by offline HTTP fixtures.
- Read-only comparison against an authorized development gateway found 26 deployments with identical titles in LiteLLM and the external plugin cache. Both builds previewed the same deployment IDs without gateway or local file changes. A preview gives no evidence of write grants.
- The Linux x64 container and Debian 13 ARM64 guest under QEMU passed the terminal smoke test and the installer, upgrade, downgrade rejection and rollback scenarios. An isolated unreachable gateway correctly failed both preview and sync without any prior local history.

### OpenCode display names

Both litectl and the predecessor use `model_info.display_name`. In fresh, network-isolated OpenCode profiles we replayed the 26 sanitized alias/title pairs from the read-only check. A mock LiteLLM endpoint also advertised exactly `low` and `high` as effort levels. The table compares resolved `/api/model` entries by ID after external plugin discovery.

| OpenCode | External plugin | Built-in LiteLLM | Matching titles | Exact effort choices |
| --- | --- | --- | --- | --- |
| 2.6.6 | 1.12.2 | Active | 0/26 | 0/26 |
| 2.6.6 | 1.12.2 | Disabled | 26/26 | 26/26 |
| 2.6.7 | 1.13.1 | Disabled | 26/26 | 26/26 |

The [2.6.6 built-in provider](https://github.com/anomalyco/opencode/blob/v2.6.6/packages/core/src/plugin/provider/litellm.ts#L356-L381) uses the alias as the model name. Separate fixtures with both old and new alias formats reproduced this behavior. The external plugin cached the expected labels in both cases. Disabling only the competing provider retained the exact IDs. See [OpenCode discovery](OPERATIONS.md#opencode-discovery) for configuration and checks. A real OpenCode 2.6.6 terminal session in a pseudo-terminal reproduced the raw aliases in `/models`. Both the saved directive and a one-process `OPENCODE_CONFIG_CONTENT` override restored readable labels. The latter also worked with an empty cache. Paseo's rendered selector remains unverified.

### Integrated beta checks · 2026-12-21

These checks used the first beta, which required adoption before sync. The current version includes supported deployments by default and offers optional alias review.

The console and CLI ran as self-contained executables. Synthetic data and throwaway virtual keys isolated the experiments from any user gateway.

- Through the TUI, adopted a database deployment in place, set its public alias and title and added a second offering. The test provider was a JSON override pointing at a loopback HTTP server. LiteLLM retained the original ID, upstream case and spaces, credential, unrelated custom metadata, explicit false and zero. Separate management probes preserved prefixed `openrouter/...:floor`, `custom_openai/...` and `aiml/...` model strings and empty effort arrays.
- Simulated manual display and vision edits. The dry run projected both changes with identical file contents before and after. Committed sync restored them. A second run found no changes. A complete synthetic catalog established exact presence. Two distinct complete absences blocked only the intended ID. An intervening preview left durable data unchanged. A same-alias sibling stayed enabled. That earlier version required manual enable on return. Confirmed removal retained the sibling and named credential.
- The TUI created and rotated a synthetic key. The store returned a verified name. No provider key appeared in the console's local files. Existing routes retained their prior credential. Listing denial and interrupted writes are covered with fake HTTP. Actual restricted grants vary by gateway. Administrative test success does not determine a least-privilege policy for another gateway.
- Public catalog browsing without management credentials returned a shared Qwen4 35B-A3B group from all four providers. The sampled combined view had 1,480 offerings including selectable variants. Provider prices and tool support can vary by backend on OpenUncensored. AI/ML API billing units can vary by model and tier. These two definitions omit unsupported rates.
- A fresh-home OpenCode **2.5.1** and [opencode-plugin-litellm](https://github.com/yuseferi/opencode-litellm) **1.12.2** ran on the isolated network. With one provider and no per-model settings, `opencode models --standalone` listed `litellm/lab/example/nova-2` after discovery. The plugin cached context 8,192, output 1,024, low/high reasoning, tool support and input/output rates of USD 0 and 2 per million. A streaming fixture round trip sent the bare model `example/nova-2`, `reasoning_effort=low`, `max_tokens=1024` and 12 tool definitions through LiteLLM to the mock backend. No tools ran. After an approved title migration the first warm invocation retained the old name. Moving aside the plugin cache and invoking discovery twice yielded `Nova Two`. Revoking the isolated client key returned HTTP 401 on the next request.
- The Linux x64 and ARM64 self-contained binaries passed install, numeric r9 to r10 upgrade, reinstall, checksum and revision rejection, clean retries after rejected first installs, rollback after a binary failed its installed version check, ownership, symlink and state preservation tests. ARM64 ran in a full Debian 13 virtual machine under QEMU on x64. The x64 command also checked and installed through a local HTTPS release fixture with no external network.
- On a disposable Debian guest, guided setup wrote mode 0600 settings under the unprivileged account. Two installations and a schedule edit yielded one cron job. A minimal environment launched sync from `/` with stdin closed. Removal preserved an unrelated entry.
- Keyboard and masking checks used a Linux pseudo-terminal. The console uses [XenoAtom.Terminal 2.7.0](https://github.com/XenoAtom/XenoAtom.Terminal/tree/3837bded149cfb11a2d54fcec1fda49e6617802b) for input, raw mode, resize, paste and terminal restoration. A small single-view renderer keeps tab state and navigation independent of framework defaults. It targets .NET 10. The selected library and XenoAtom.Ansi use BSD-2-Clause. Wcwidth uses MIT. See [notices](../NOTICE.md).

### Limits

Real provider inference, billing, context enforcement, production permissions, native ARM64 hardware, Paseo, team routes and multi-replica consistency remain unverified. Discovery metadata can describe a model that the selected account cannot call. There was no public release or change to a production installation during these checks.

### Endpoint pricing and clearing

In a disposable isolated LiteLLM 1.112.2 and PostgreSQL 16.11 lab, a temporary admin virtual key created two synthetic database deployments. PATCH of `litellm_params.input_cost_per_token` to null removed the explicit parameter. Targeted GET returned an effective input rate in `model_info` of 0.0000025 for `openai/gpt-4o` and zero for an unknown route. Explicit zero survived as zero on both. A second null restored each fallback. The other rate stayed intact. This tests discovery, not the amount billed on inference. No automatic clearing is performed.

Public [OpenRouter endpoint data](https://openrouter.ai/api/v1/models/deepseek/deepseek-v4.1-flash-1214/endpoints) exposed per-token prices and overrides across 66 endpoints for the sampled route. The highest input and output were $0.90 and $3.65 per million tokens. [OpenUncensored model detail](https://api.openuncensored.com/v1/models/deepseek-v4.1-flash-1214-uncensored) exposed seven providers and maxima of $0.40 and $1.40 per million. Both are snapshots. Listing data alone was insufficient. This supersedes the earlier omission of OpenUncensored rates. No provider account, inference or payment was used for these public checks.

A read-only preview of 26 development models found 17 endpoint estimates and 15 changed models. No live model changes were applied. Expiry, opt-in retirement removal, stale evidence, sibling preservation and interrupted writes are covered with synthetic HTTP fixtures. The underlying block and single-ID removal contracts were tested separately in the disposable lab.

### AI/ML API token prices

The [model list](https://docs.aimlapi.com/api-references/service-endpoints/complete-model-list) accepts [expanded pricing](https://api.aimlapi.com/v1/models?type=openai%2Fchat-completions&include=modalities,capabilities,pricing). The sampled DeepSeek V4.1 Flash 1214 schedule includes rates twice the default. Use independent maxima from the exact catalog row. Leave missing cache writes unknown.

### OpenAI-compatible credential labels

LiteLLM 1.112.2's credential form identifies OpenAI-Compatible Chat Completions as `OpenAI_Compatible`. On the development gateway, PATCH with only `credential_info.custom_llm_provider` updated both Openference and OpenUncensored. The credential list retained the same masked values and display names. The 26 model routes, aliases, titles, blocked flags and token prices were unchanged. Creation and rotation payloads for these providers are covered by fake HTTP tests.

### Separate routing adapters

LiteLLM 1.112.2 Router sent identical model IDs, bearer authentication and chat paths to an isolated mock upstream for both route formats across the sampled AI/ML API, OpenRouter, Openference and OpenUncensored offerings. In a disposable database proxy, PATCH of `litellm_params.model` and `custom_llm_provider` with the existing model ID preserved explicit prices, limits, capabilities, titles and credential references. The inventory response can omit inferred `key`, `litellm_provider`, `supported_openai_params` and unset defaults after changing formats. Compare explicit values separately. Existing routes are never converted by ordinary sync.

The eight-row development migration preserved all 26 OpenCode titles, costs, limits and variants. Two AI/ML API routes without explicit output limits lost an inferred `max_tokens` equal to the input limit. OpenCode retained its original context and output limits. After refresh the inferred temperature flag disappeared on three Openference DeepSeek routes and appeared on one AI/ML API DeepSeek route. Both route formats forwarded explicit temperature to the mock endpoint. Upstream acceptance was not tested.

### OpenAI parameters and temperature

On an isolated 1.112.2 gateway, explicit `model_info.supported_openai_params` replaced the inferred array in `/v1/model/info`, including when the replacement was empty. On the development gateway, a 26-model sync changed 21 parameter arrays. The five OpenUncensored models lacked applicable data. A second preview found no changes. After refresh, OpenCode's resolved temperature flags matched LiteLLM on all 26 models. Seven OpenRouter routes advertised temperature and one AI/ML API route retained a previously inferred flag. Titles, prices, limits, other capabilities and reasoning variants were unchanged.

The [OpenCode LiteLLM plugin](https://github.com/yuseferi/opencode-litellm) exposes only selected capabilities from the array. Streaming chat requests with temperature 0 and 0.8 succeeded on three Openference DeepSeek Flash 1214 variants and the AI/ML API base route. The free variant required streaming. All four showed reasoning usage at temperature 0. Acceptance alone cannot prove a sampling effect. [DeepSeek's thinking mode documentation](https://api-docs.deepseek.com/guides/thinking_mode/) describes ignored sampling parameters.

### Authoritative parameter sync

With `sync.expose_temperature` defaulting to false, the development sync replaced 13 lists. Eight lost the temperature flag, including two DeepSeek lists with additional inferred entries. Five OpenUncensored routes received explicit empty lists. After refresh, all 26 deployments matched the preview at `/v1/model/info` and none advertised temperature in OpenCode. Aliases, names, rates, limits, other client capabilities and reasoning variants matched the pre-sync snapshot. This supersedes the earlier merge behavior.

### OpenUncensored backend discovery

The [routing documentation](https://openuncensored.com/docs) describes preference for tool-capable hosts. The [Thinking variant](https://openuncensored.com/models/deepseek-v4.1-flash-1214-uncensored-thinking) documents reasoning, with no published effort enumeration in the backend details. Exact detail responses for all five development offerings advertised tools and streaming on at least one configured host.

Both the provider listing and [Ergo details](https://api.openuncensored.com/v1/models/ergo-uncensored) reported unavailable with a single offline host. The first sync blocked that deployment and updated the other four. The second sync updated its capabilities while blocked. LiteLLM retained 26 administrative records. Its serving list and the refreshed OpenCode service showed the same 25 aliases. All four visible OpenUncensored models had tools enabled and no selectable effort variants. LiteLLM reported reasoning support with an empty effort list on the Thinking variant. A third preview found no changes. Recovery and manual enable after an outage are covered by offline tests. No live tool execution was needed for discovery verification.

### Outage recovery

Recovery uses the same single-ID block operation and read-back verification as a manual enable. Fake HTTP coverage includes an offline → online cycle, degraded and stale responses, policy changes, route and credential changes, manual ownership, pause and exclusion, stale approvals, and interrupted enable verification. Old automatic blocks without explicit outage ownership never trigger automatic recovery. No live outage was forced to test recovery.

### Catalog disappearance and return

The development gateway check found 488 OpenRouter rows with a matching total and explicit null next link. Openference (78), AI/ML API (355 chat rows) and OpenUncensored (68) used single-page list envelopes without totals. OpenUncensored also supplied links for separate media listings. A small silent omission is indistinguishable from removal on these three services. Positive HTTP Age disqualifies an observation even on Openference, where the provider may cache a response for 60 seconds despite a fresh query.

Simulated HTTP tests cover disappearance, stale return, eligible return, repeated disappearance and Keep disabled for each provider. The live check exercised real listings without forcing a disappearance.

### AI/ML API chat schemas and reasoning controls

Checked the public [standard DeepSeek](https://api.aimlapi.com/docs-json?model=deepseek%2Fdeepseek-v4.1-flash-1214&endpoint=openai%2Fchat-completions) and [uncensored DeepSeek](https://api.aimlapi.com/docs-json?model=aimlapi%2Fdeepseek-v4.1-flash-1214-uncensored&endpoint=openai%2Fchat-completions) request schemas. Both advertise none, low, medium, high and max across their alternatives. One uncensored alternative omits low and describes medium as an alias for high. Qwen3.8 Flash advertises none, low, medium and high. Ergo 1.0 Uncensored has no selector.

On the authorized development gateway, small paid arithmetic requests initially produced reasoning tokens even for none. Explicitly allowing reasoning_effort in comparison requests suppressed reasoning for none. After syncing four deployments, repeated ordinary Chat Completions calls without that request override succeeded for all 14 model and effort pairs. None returned no reasoning content or positive reasoning token count on all three models. All other choices returned reasoning tokens, including low on the uncensored route. This verifies on/off behavior and acceptance of each choice. Distinct computational budgets for every label remain unverified.

Refreshed OpenCode discovery and checked the resolved model list. The 25 serving aliases and titles matched LiteLLM. Only three variant lists changed, with the expected reasoningEffort settings. Costs, limits and capabilities were unchanged. Ergo had no variants and temperature remained hidden. The paid calls used the LiteLLM endpoint directly.

### Openference reasoning toggles

The [reasoning reference](https://docs.openference.com/api-reference/models) distinguishes intensity from toggling. The [Qwen4 model page](https://www.openference.com/models/Qwen4-35B-A3B-Uncensored) also documents the off switch. Previous streaming tests through the development gateway observed zero reasoning tokens with `none` on DeepSeek V4.1 Flash 1214 (standard, free and uncensored) and Qwen4 35B A3B Uncensored (paid and free). The [catalog notes](https://docs.openference.com/models/catalog) identify Qwen3.8 27B as a counterexample to assuming every effort selector includes an off switch.

The live sync changed only the five effort lists. After refreshing discovery, the resolved OpenCode service returned `reasoningEffort: "none"` alongside low, high and max on all five routes. The other recorded client settings for all 25 visible models matched the pre-sync snapshot.

### First public release

For [r1](https://github.com/bobapplemac/litectl/releases/tag/r1), the x64 and ARM64 GitHub-hosted jobs ran the test suite and exercised the self-contained console on their native architecture. A clean Debian 13 x64 container installed the public release via the README pipeline as an unprivileged user. The installed executable was root-owned (0755) and settings belonged to the runtime account (0600). Both update commands recognized the current version. Replacing only the executable in that test container with a development build exercised the public updater. It restored the exact release binary, kept the previous executable and preserved settings and a data fixture. That release used signing, which has since been removed.
