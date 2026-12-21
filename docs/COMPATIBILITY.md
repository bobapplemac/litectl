# Compatibility and verification

## Phase 0 · 2026-12-21

Disposable, single-instance LiteLLM 1.112.2 (official AMD64 image at `sha256:3c608333c550304e7fbfa2bcfc0cb9d6a901bba99d9b797d0ea1e3dcb268ed6f`) with database models enabled, temporary PostgreSQL 16.11 and internal networking. Version checked via OpenAPI. Examined the installed [management handlers](https://github.com/BerriAI/litellm/blob/9188ff7f8306f9be0ccf5f70fd6481d4c80c19ac/litellm/proxy/management_endpoints/model_management_endpoints.py) and [credential handlers](https://github.com/BerriAI/litellm/blob/9188ff7f8306f9be0ccf5f70fd6481d4c80c19ac/litellm/proxy/credential_endpoints/endpoints.py). Synthetic lab administration bootstrapped a separate admin-owned virtual key. All contract probes below used that virtual key. No production credentials, inference or shared database.

| Action | Needed access and observed behavior |
| --- | --- |
| Discover | GET `/model/info` returned a key-scoped data array. `?litellm_model_id=…` selected a single ID. A never-initialized router returned HTTP 500. Do not interpret arbitrary errors as empty inventory. |
| Credentials | GET `/credentials` and `/credentials/by_name/{name}` returned names and masked values. POST `/credentials` with name, provider info and API key succeeded. PATCH `/credentials/{name}` with empty credential_info and new credential_values.api_key preserved provider info. A masked read cannot verify the new secret or inference. |
| Register | POST `/model/new` accepted a supplied model_info.id, named reference, bare model and custom_llm_provider. Inventory preserved the exact model including whitespace. New IDs may require new grants. |
| Adopt, sync | PATCH `/model/{id}/update` with model_name, model_info including the same ID and a narrow litellm_params pricing delta renamed an individual global row in place. Display name, false vision and explicit zero input rate survived. Credential, base, model and unrelated custom metadata were preserved. Recheck and verify each write. |
| Release | Nested marker persisted after null PATCH. **Use local JSON ownership** bound to gateway, deployment ID and routing identity. Backup matters. Loss of ownership requires adoption. Never import the predecessor's provider tag as ownership. |
| Block | PATCH the same concrete route with a top-level blocked boolean. Targeted read reflects model_info.blocked, verified both directions. Never auto-enable. |
| Remove | POST `/model/delete` with the exact id returned a success message naming the ID. GET for the deleted ID returned 400, the sibling under the same alias, an unrelated row and the named credential survived. Verify inventory and response together. |
| Delete credential | DELETE `/credentials/{name}` returned success then by-name GET returned 404 in the disposable lab. Even the paginated `/v2/model/info` view with team inclusion only describes loaded deployments. No proof of complete dependency coverage was established. Keep deletion unavailable when coverage is uncertain. |

Use a dedicated revocable management identity. Test concrete grants on the intended version. A successful read never establishes mutation permission. The [predecessor report](https://github.com/bobapplemac/litellm-model-sync/blob/eb9e477ec3e68e0ff79d10c96dae85947abe853c/docs/COMPATIBILITY.md) documents path grants covering more than one method, additional rights needed for credential enumeration, and no effective conditional PATCH. A local lock cannot exclude GUI changes during a server write. Only ordinary global DB deployments are eligible.

## Catalog evidence

Read public manifests' endpoints with an identifying user agent. [OpenRouter](https://openrouter.ai/api/v1/models) returned 480 raw rows, total_count 480 and null links.next. The sampled response had positive Age despite no-cache, so that fetch cannot count toward a block. Only fresh unfiltered responses passing all guards qualify. [Openference](https://api.openference.com/v1/models) returned 69, [AI/ML API](https://api.aimlapi.com/v1/models?type=openai%2Fchat-completions&include=modalities,capabilities) 352, [OpenUncensored](https://api.openuncensored.com/v1/models) 68. Those three lack equivalent completeness evidence and remain warning-only. Counts can change. [models.dev](https://models.dev/catalog.json) supplies identity evidence only.

Installed OpenCode/Paseo discovery, provider acceptance of specific routes and effort levels, token enforcement, invoicing, team and multi-replica semantics need separate authorized verification.
