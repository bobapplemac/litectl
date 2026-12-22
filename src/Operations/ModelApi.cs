using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Litectl;

internal sealed class ApiError(string operation, HttpStatusCode? status = null, string? reason = null) : Exception(
    status is null ? $"{operation} {reason ?? "failed to reach the server"}." : $"{operation} returned HTTP {(int)status}.")
{
    public HttpStatusCode? Status { get; } = status;
    public bool MayHaveCommitted => Status is null or HttpStatusCode.RequestTimeout || (int)Status >= 500;
}

internal sealed partial class ModelApi(HttpClient http, Settings settings, Func<string, string?> environment)
{
    private const int ResponseLimit = 16 * 1024 * 1024;
    private readonly string managementOrigin = settings.Gateway;
    private readonly Lazy<string> key = new(() => settings.ManagementKey(environment));
    private readonly TimeSpan timeout = TimeSpan.FromSeconds(30);
    private const int retries = 2;

    public static HttpClient OpenClient(HttpMessageHandler? handler)
    {
        var client = handler is null ? new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        }) : new HttpClient(handler, disposeHandler: false);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    public async Task<IReadOnlyList<Deployment>> Inventory(CancellationToken cancellation, string? id = null)
    {
        string path = "/model/info" + (id is null ? "" : "?litellm_model_id=" + Uri.EscapeDataString(id));
        var json = await Management(HttpMethod.Get, path, "LiteLLM inventory", null, cancellation);
        var rows = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("data", out var data) ? data : default;
        if (rows.ValueKind != JsonValueKind.Array)
            throw new ConfigurationError("LiteLLM inventory did not return a deployment array.");
        var deployments = new List<Deployment>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            var deployment = Deployment.Parse(row);
            if (!ids.Add(deployment.Id) || id is not null && deployment.Id != id)
                throw new ConfigurationError("LiteLLM inventory returned duplicate or unexpected deployment IDs.");
            deployments.Add(deployment);
        }
        return deployments;
    }

    public async Task<Deployment> Read(string id, CancellationToken cancellation) =>
        (await Inventory(cancellation, id)).SingleOrDefault()
        ?? throw new ConfigurationError("The deployment was no longer visible during verification.");

    public Task<JsonElement> Registry(CancellationToken cancellation) =>
        Public(new Uri("https://models.dev/catalog.json"), cancellation);

    public Task<JsonElement> Public(Uri uri, CancellationToken cancellation) =>
        Send(HttpMethod.Get, uri, new Dictionary<string, string> { ["User-Agent"] = "litectl/" + Program.Revision },
            null, "Registry request", true, cancellation);

    public Task<JsonElement> Create(object payload, CancellationToken cancellation) =>
        Management(HttpMethod.Post, "/model/new", "LiteLLM model create", payload, cancellation);

    public Task<JsonElement> Patch(string id, object payload, CancellationToken cancellation)
    {
        return Management(HttpMethod.Patch, UpdatePath(id), "LiteLLM deployment PATCH", payload, cancellation);
    }

    public Task<JsonElement> SetBlocked(string id, bool blocked, CancellationToken cancellation) =>
        Management(HttpMethod.Patch, UpdatePath(id), "LiteLLM deployment block status PATCH", new { blocked }, cancellation, readMutationResponse: true);

    private static string UpdatePath(string id)
    {
        if (id is "." or ".." || id.Contains('/') || id.Contains('\\'))
            throw new ConfigurationError("The deployment ID is invalid for a targeted update.");
        return $"/model/{Uri.EscapeDataString(id)}/update";
    }

    private static bool Fresh(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentRange is null
        && (!response.Headers.Contains("Age") || response.Headers.Age == TimeSpan.Zero)
        && !response.Headers.Any(h => h.Key.ToLowerInvariant() is "x-next-page" or "x-next-cursor" or "x-has-more"
            or "x-page" or "next-page" or "x-pagination" or "x-pagination-next" or "x-total-pages" or "x-page-count" or "x-total-count")
        && (!response.Headers.TryGetValues("Link", out var links) || !links.Any(value =>
            value.Contains("next", StringComparison.OrdinalIgnoreCase)));

    public async Task<CatalogSnapshot> Catalog(ProviderDefinition provider, CancellationToken cancellation, bool forSync = false)
    {
        bool wholeResponse = false;
        JsonElement json = await Fetch(provider, null, cancellation, response =>
            wholeResponse = Fresh(response), forSync);
        var result = Litectl.Catalog.Normalize(provider, json) with { FreshResponse = wholeResponse };
        if (result.ObservedIds.Count == 0)
            throw new ConfigurationError("The upstream catalog is empty.");
        if (provider.Catalog.SinglePage)
        {
            // Fail closed on envelope changes, including any new pagination or truncation fields.
            bool complete = wholeResponse && Deployment.Text(json, "object") == "list"
                && json.EnumerateObject().All(p => p.Name is "object" or "data"
                    || provider.Id == "openuncensored" && p.Name == "ou" && p.Value.ValueKind == JsonValueKind.Object
                    && p.Value.EnumerateObject().All(v => v.Name is ("note" or "image_models" or "video_models" or "docs")
                        && v.Value.ValueKind == JsonValueKind.String));
            return result with { HasCompleteEnvelope = complete };
        }
        if (!wholeResponse || provider.Catalog.Completeness is not { } completeness)
            return result;
        var count = Metadata.Read(json, completeness.TotalCountPath);
        var next = Metadata.Read(json, completeness.NextPagePath);
        return result with
        {
            HasCompleteEnvelope = count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int total)
                && total == result.ObservedIds.Count && next.ValueKind == JsonValueKind.Null
                && !json.EnumerateObject().Any(p => p.Name is "has_more" or "next_cursor" or "pagination"
                    or "partial" or "truncated" or "error")
        };
    }

    public async Task<CatalogModel> Details(ProviderDefinition provider, CatalogModel model, CancellationToken cancellation)
    {
        if (provider.Diagnostics?.AimlChatSchema == true)
        {
            try
            {
                var schema = await Public(AimlSchema.Url(model.Id), cancellation);
                return AimlSchema.Read(model, schema);
            }
            catch (Exception e) when (e is ApiError or ConfigurationError or FormatException)
            {
                cancellation.ThrowIfCancellationRequested();
                return model with { InvalidParameters = true,
                    Warnings = [.. model.Warnings, "AI/ML API schema unavailable or invalid · effort levels and request parameters preserved"] };
            }
        }
        if (provider.ModelDetails is null)
            return model;
        if (provider.Diagnostics?.EndpointPricing is { } format)
        {
            try
            {
                bool fresh = false;
                var endpoint = await Fetch(provider, model.Id, cancellation, response => fresh = Fresh(response));
                if (format == "openuncensored") model = OpenUncensored.Details(model, endpoint, fresh);
                return EndpointPrices.Read(model, endpoint, format == "openrouter");
            }
            catch (Exception e) when (e is ApiError or ConfigurationError)
            {
                cancellation.ThrowIfCancellationRequested();
                return EndpointPrices.Unknown(format == "openuncensored" ? OpenUncensored.Unverified(model) : model);
            }
        }
        JsonElement data = await Fetch(provider, model.Id, cancellation);
        if (data.ValueKind != JsonValueKind.Object)
            throw new ConfigurationError("The upstream model detail response is not an object.");
        var id = Metadata.Read(data, provider.Catalog.ModelIdPath);
        if (Metadata.Present(id) && (id.ValueKind != JsonValueKind.String || id.GetString() != model.Id))
            throw new ConfigurationError("The upstream detail response has an unexpected model ID.");
        return Litectl.Catalog.WithDetails(provider, model, data);
    }

    private ProviderRequest Request(ProviderDefinition provider, string? model)
    {
        string? Resolve(string name)
        {
            var value = environment(name);
            if (!string.IsNullOrEmpty(value) && settings.Configured
                && (settings.Get<string>("litellm.management_key") == "${" + name + "}" || value == key.Value))
                throw new ConfigurationError("Use a separate catalog credential.");
            return value;
        }
        return ProviderRequest.Resolve(provider, model, Resolve);
    }

    // Bind private caches and presence history to the request, without storing resolved headers.
    public string CatalogScope(Manifest manifest)
    {
        var request = Request(manifest.Definition, null);
        var inputs = request.Headers.Where(p => p.Key != "User-Agent").OrderBy(p => p.Key);
        return Disk.Hash(manifest.Unresolved + "\n" + JsonSerializer.Serialize(inputs) + "\n" + request.Body?.ToJsonString());
    }

    private Task<JsonElement> Fetch(ProviderDefinition provider, string? model, CancellationToken cancellation,
        Action<HttpResponseMessage>? inspect = null, bool forSync = false)
    {
        var request = Request(provider, model);
        // The nonce is transport-only. The catalog scope must stay stable between independent reads.
        if (forSync && model == null && provider.Catalog.RefreshQuery)
        {
            var url = new UriBuilder(request.Url);
            var nonce = "_=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            url.Query = url.Query.Length == 0 ? nonce : url.Query[1..] + "&" + nonce;
            request = request with { Url = url.Uri };
        }
        IReadOnlyDictionary<string, string> headers = request.Headers;
        if (model is null && provider.Catalog.TracksAbsences || provider.Diagnostics?.EndpointPricing == "openuncensored")
            headers = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase) { ["Cache-Control"] = "no-cache" };
        return Send(new HttpMethod(request.Method), request.Url, headers, request.Body?.ToJsonString(),
            model is null ? "Upstream catalog request" : "Upstream model detail request", true, cancellation, inspect);
    }

    private Task<JsonElement> Management(HttpMethod method, string path, string label, object? body, CancellationToken cancellation,
        bool readMutationResponse = false)
        => Send(method, new Uri(managementOrigin + path), new Dictionary<string, string> { ["Authorization"] = "Bearer " + key.Value },
            body is null ? null : JsonSerializer.Serialize(body), label, method == HttpMethod.Get || readMutationResponse, cancellation);

    private async Task<JsonElement> Send(HttpMethod method, Uri uri, IReadOnlyDictionary<string, string> headers,
        string? body, string operation, bool readResponse, CancellationToken cancellation, Action<HttpResponseMessage>? inspect = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            TimeSpan? wait = null;
            bool canRetry = method == HttpMethod.Get && attempt < retries;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(timeout);
            try
            {
                using var request = new HttpRequestMessage(method, uri);
                request.Headers.UserAgent.ParseAdd("litectl/" + Program.Revision);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                foreach (var (name, value) in headers)
                {
                    if (!name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) && !request.Headers.TryAddWithoutValidation(name, value))
                        throw new ConfigurationError("A configured request header could not be sent.");
                }
                if (body is not null)
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (response.IsSuccessStatusCode)
                {
                    inspect?.Invoke(response);
                    return readResponse ? await ReadJson(response.Content, operation, deadline.Token) : default;
                }

                if (!canRetry || response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
                    && (int)response.StatusCode < 500)
                    throw new ApiError(operation, response.StatusCode);
                wait = response.Headers.RetryAfter?.Delta;
                if (wait is null && response.Headers.RetryAfter?.Date is { } date)
                    wait = date - DateTimeOffset.UtcNow;
                // Honor a long Retry-After by stopping instead of retrying before the server's deadline.
                if (wait > TimeSpan.FromSeconds(30))
                    throw new ApiError(operation, response.StatusCode);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                if (!canRetry)
                    throw new ApiError(operation, reason: "timed out");
            }
            catch (Exception error) when (error is HttpRequestException or IOException)
            {
                if (!canRetry)
                    throw new ApiError(operation);
            }

            TimeSpan backoff = TimeSpan.FromMilliseconds(Math.Min(2000, 100 * (1 << attempt)) + Random.Shared.Next(50));
            await Task.Delay(wait > backoff ? wait.Value : backoff, cancellation);
        }
    }

    private static async Task<JsonElement> ReadJson(HttpContent content, string operation, CancellationToken cancellation)
    {
        if (content.Headers.ContentLength > ResponseLimit)
            throw new ConfigurationError($"{operation} exceeded the response size limit.");
        using var buffer = new MemoryStream();
        await using var input = await content.ReadAsStreamAsync(cancellation);
        byte[] chunk = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(chunk, cancellation)) > 0)
        {
            if (buffer.Length + count > ResponseLimit)
                throw new ConfigurationError($"{operation} exceeded the response size limit.");
            buffer.Write(chunk, 0, count);
        }

        try
        {
            using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ConfigurationError($"{operation} did not return valid JSON.");
        }
    }
}

internal sealed record Deployment(string Id, string Alias, string Model, JsonElement Parameters, JsonElement Info)
{
    public const string AssociationKey = "litellm_model_sync_provider";

    public bool? Blocked => Boolean(Info, "blocked");
    public string? Credential => Text(Parameters, "litellm_credential_name");
    public string? Adapter => Text(Parameters, "custom_llm_provider");
    public string? ApiBase => Text(Parameters, "api_base");
    public string? Provider => Text(Info, AssociationKey);
    public bool CanRemove => Boolean(Info, "db_model") == true;
    public bool CanWrite => CanRemove
        && !Metadata.Present(Value(Info, "team_id")) && !Metadata.Present(Value(Info, "team_public_model_name"))
        && Value(Info, "member_auto_router").ValueKind != JsonValueKind.True;

    public static Deployment Parse(JsonElement row)
    {
        var info = Value(row, "model_info");
        var parameters = Value(row, "litellm_params");
        string? id = Text(info, "id");
        string? model = Text(parameters, "model");
        string? alias = Text(row, "model_name");
        if (!ValidIdentity(id) || !ValidIdentity(model) || !ValidIdentity(alias))
            throw new ConfigurationError("LiteLLM inventory contains an invalid deployment identity.");
        return new(id!, alias!, model!, parameters, info);
    }

    public static bool ValidIdentity(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
    public static JsonElement Value(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) ? value : default;
    public static bool? Boolean(JsonElement source, string name) => Value(source, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    public static string? Text(JsonElement source, string name)
    {
        var value = Value(source, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
