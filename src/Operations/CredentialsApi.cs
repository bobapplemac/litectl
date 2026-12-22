using System.Net;
using System.Text.Json;

namespace Litectl;

internal enum Access { Untested, Verified, Missing, Denied, Ambiguous, Failed }

internal sealed record NamedCredential(string Name, Access Status, string? Adapter = null, string? Source = null)
{
    public static bool Valid(string name) => name.Length <= 256 && Deployment.ValidIdentity(name)
        && !name.Contains('\\') && !name.Split('/').Any(s => s is "" or "." or "..");

    public static NamedCredential From(JsonElement item)
    {
        var name = Deployment.Text(item, "credential_name");
        if (name == null || !Valid(name)) throw new ConfigurationError("Invalid LiteLLM credential name.");
        var adapter = Deployment.Text(Deployment.Value(item, "credential_info"), "custom_llm_provider");
        return new(name, Access.Verified, adapter, Deployment.Text(item, "source"));
    }
}

internal sealed record CredentialList(Access Listing, Dictionary<string, NamedCredential> Names)
{
    public static CredentialList Empty => new(Access.Untested, []);
    public Access Status(string name) => Names.TryGetValue(name, out var item) ? item.Status : Access.Untested;
}

internal sealed partial class ModelApi
{
    private static string CredentialPath(string name)
    {
        if (!NamedCredential.Valid(name)) throw new ConfigurationError("Invalid credential name.");
        return string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
    }

    public async Task<NamedCredential> Lookup(string name, CancellationToken token)
    {
        try
        {
            var item = await Management(HttpMethod.Get, "/credentials/by_name/" + CredentialPath(name),
                "LiteLLM named credential lookup", null, token);
            var found = NamedCredential.From(item);
            if (found.Name != name) throw new ConfigurationError("LiteLLM returned a different credential name.");
            return found;
        }
        catch (ApiError e) when (e.Status == HttpStatusCode.NotFound) { return new(name, Access.Missing); }
        catch (ApiError e) when (e.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new(name, Access.Denied);
        }
    }

    public async Task VerifyCredential(string name, CancellationToken token)
    {
        var result = await Lookup(name, token);
        if (result.Status != Access.Verified)
            throw new ConfigurationError($"The named credential could not be verified ({result.Status}).");
    }

    public async Task<CredentialList> Discover(IEnumerable<string> expected, CancellationToken token)
    {
        var names = new Dictionary<string, NamedCredential>();
        Access listing;
        try
        {
            var result = await Management(HttpMethod.Get, "/credentials", "LiteLLM credential list", null, token);
            var credentials = Deployment.Value(result, "credentials");
            if (Deployment.Boolean(result, "success") != true || credentials.ValueKind != JsonValueKind.Array)
                throw new ConfigurationError("Unexpected credential list format.");
            foreach (var item in credentials.EnumerateArray())
            {
                var value = NamedCredential.From(item);
                if (!names.TryAdd(value.Name, value))
                    names[value.Name] = new(value.Name, Access.Ambiguous);
            }
            listing = Access.Verified;
        }
        catch (Exception e) when (e is ApiError or ConfigurationError)
        {
            names.Clear();
            listing = e is ApiError { Status: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized }
                ? Access.Denied : Access.Failed;
        }

        foreach (string name in expected.Distinct())
        {
            if (names.ContainsKey(name)) continue;
            try { names[name] = await Lookup(name, token); }
            catch (Exception e) when (e is ApiError or ConfigurationError) { names[name] = new(name, Access.Failed); }
        }
        return new(listing, names);
    }

    public async Task SaveCredential(string name, string credentialProvider, string secret, bool replace, CancellationToken token)
    {
        if (!NamedCredential.Valid(name) || string.IsNullOrWhiteSpace(secret) || secret.Any(char.IsControl)
            || secret == key.Value || secret.Contains("${"))
            throw new ConfigurationError("Use a valid name and a separate provider API key.");
        string path = replace ? "/credentials/" + CredentialPath(name) : "/credentials";
        var payload = new
        {
            credential_name = name,
            credential_info = replace ? (object)new { } : new { custom_llm_provider = credentialProvider },
            credential_values = new { api_key = secret }
        };
        await Management(replace ? HttpMethod.Patch : HttpMethod.Post, path, "LiteLLM credential write", payload, token);
    }

    public async Task DeleteDeployment(string id, CancellationToken token)
    {
        var result = await Management(HttpMethod.Post, "/model/delete", "LiteLLM deployment removal", new { id }, token,
            readMutationResponse: true);
        if (Deployment.Text(result, "message") != $"Model: {id} deleted successfully")
            throw new ConfigurationError("Removal response did not acknowledge the exact ID. Review before continuing.");
    }
}
