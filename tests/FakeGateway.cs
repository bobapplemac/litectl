using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

internal sealed class FakeGateway : HttpMessageHandler
{
    public const string Route = "deepseek/deepseek-v4.1-flash-1017";
    public const string Unrelated = "google/gemini-3.8-flash";
    public readonly Dictionary<string, JsonObject> Rows = [];
    public readonly HashSet<string> Credentials = ["openrouter"];
    public readonly List<string> Calls = [];
    public List<string> Writes => Calls.Where(c => !c.StartsWith("GET ")).ToList();
    public JsonObject? LastCredentialInfo { get; private set; }
    public bool DenyListing { get; set; }
    public bool DenyLookup { get; set; }
    public bool DenyCatalog { get; set; }
    public bool LoseReply { get; set; }
    public string[] LastPatchFields { get; private set; } = [];
    public bool IgnorePatch { get; set; }
    public bool Stale { get; set; }
    public int? Total { get; set; }
    public JsonArray Models = [Item(Route), Item(Unrelated)];
    public Action<HttpRequestMessage>? Before { get; set; }
    public Func<HttpRequestMessage, HttpResponseMessage?>? Instead { get; set; }

    public static JsonObject Item(string id) => JsonSerializer.SerializeToNode(new
    {
        id, name = "Synthetic " + id, context_length = 8192,
        architecture = new { input_modalities = new[] { "text" } },
        supported_parameters = new[] { "reasoning", "tools" },
        reasoning = new { supported_efforts = Array.Empty<string>() },
        pricing = new { prompt = "0.00000", completion = "0.0000025" },
        top_provider = new { max_completion_tokens = 1000 },
        endpoints = new[] { "/api/v1/chat/completions" }
    })!.AsObject();

    public Deployment Add(string id, string alias = "Old", string route = Route, string credential = "openrouter")
    {
        Rows.Add(id, JsonSerializer.SerializeToNode(new
        {
            model_name = alias,
            litellm_params = new { model = "openrouter/" + route, api_base = "https://openrouter.ai/api/v1/", litellm_credential_name = credential },
            model_info = new { id, db_model = true, blocked = false, custom = "keep", supports_vision = true }
        })!.AsObject());
        return Get(id);
    }

    public Deployment Get(string id) => Deployment.Parse(JsonSerializer.SerializeToElement(Rows[id]));
    public JsonObject Info(string id) => Rows[id]["model_info"]!.AsObject();
    public JsonObject Params(string id) => Rows[id]["litellm_params"]!.AsObject();
    public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value)) };
    private static HttpResponseMessage Denied() => Json(new { error = "private-diagnostic" }, HttpStatusCode.Forbidden);
    private static object Credential(string name) => new { credential_name = name, source = "db", credential_values = new { api_key = "ignored-secret" } };
    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name + ".json"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        Calls.Add(request.Method + " " + uri.PathAndQuery);
        Before?.Invoke(request);
        if (Instead?.Invoke(request) is { } overrideResponse) return overrideResponse;
        if (uri.Host != "localhost")
        {
            Assert.Null(request.Headers.Authorization);
            if (uri.Host == "models.dev") return Json(JsonNode.Parse(Fixture("registry"))!);
            if (uri.Host == "huggingface.co") return Json(new { id = "org/weights", api_key = "secret-hf" });
            if (DenyCatalog) return Denied();
            if (path.EndsWith("/endpoints"))
            {
                string id = Uri.UnescapeDataString(path["/api/v1/models/".Length..^"/endpoints".Length]);
                var pricing = Models.FirstOrDefault(m => m?["id"]?.GetValue<string>() == id)?["pricing"];
                return Json(new { data = new { id, endpoints = new[] { new { pricing } } } });
            }
            var result = uri.Host == "api.openuncensored.com"
                ? Json(new { @object = "list", data = Models, ou = new { note = "chat", image_models = "images", video_models = "videos", docs = "docs" } })
                : uri.Host != "openrouter.ai" ? Json(new { @object = "list", data = Models })
                : Json(new { data = Models, total_count = Total ?? Models.Count, links = new { next = (string?)null }, secret = "secret-catalog" });
            if (Stale) result.Headers.Age = TimeSpan.FromSeconds(60);
            return result;
        }

        Assert.Equal("Bearer synthetic-management", request.Headers.Authorization?.ToString());
        if (request.Method == HttpMethod.Get)
        {
            if (path == "/credentials") return DenyListing ? Denied() : Json(new { success = true, credentials = Credentials.Select(Credential) });
            if (path.StartsWith("/credentials/by_name/"))
            {
                string name = Uri.UnescapeDataString(path["/credentials/by_name/".Length..]);
                if (DenyLookup) return Denied();
                return Credentials.Contains(name) ? Json(Credential(name)) : Json(new { }, HttpStatusCode.NotFound);
            }
            if (path == "/model/info")
            {
                string? id = uri.Query == "" ? null : Uri.UnescapeDataString(uri.Query.Split('=').Last());
                return Json(new { data = Rows.Where(p => id == null || p.Key == id).Select(p => p.Value) });
            }
        }
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        object reply = new { success = true };
        if (path == "/model/new")
        {
            var id = body["model_info"]!["id"]!.GetValue<string>();
            Rows.Add(id, body);
            Info(id)["db_model"] = true;
            Info(id)["blocked"] = false;
        }
        else if (path == "/model/delete")
        {
            var id = body["id"]!.GetValue<string>();
            Assert.True(Rows.Remove(id));
            reply = new { message = $"Model: {id} deleted successfully" };
        }
        else if (path.StartsWith("/credentials"))
        {
            LastCredentialInfo = body["credential_info"]!.AsObject();
            string name = body["credential_name"]!.GetValue<string>();
            if (request.Method == HttpMethod.Post) Assert.True(Credentials.Add(name));
            else Assert.Contains(name, Credentials);
        }
        else if (path.StartsWith("/model/") && path.EndsWith("/update"))
        {
            string id = Uri.UnescapeDataString(path.Split('/')[2]);
            LastPatchFields = body.Select(p => p.Key).ToArray();
            if (body["model_info"] != null) Assert.Equal(id, body["model_info"]!["id"]!.GetValue<string>());
            if (!IgnorePatch)
            {
                foreach (var (key, value) in body)
                {
                    if (key == "blocked") Info(id)["blocked"] = value!.DeepClone();
                    else if (key == "model_name") Rows[id]["model_name"] = value!.DeepClone();
                    else foreach (var (field, node) in value!.AsObject()) Rows[id][key]![field] = node!.DeepClone();
                }
            }
        }
        else throw new InvalidOperationException("Unexpected request");
        if (LoseReply) throw new HttpRequestException("secret-error");
        return Json(reply);
    }
}
