using System.Text.Json;

namespace Litectl;

internal sealed record Association(string Primary, string[] Alternatives, bool Disconnected = false)
{
    public IEnumerable<string> All() => Alternatives.Prepend(Primary);
    public Association Select(string name) => new(name, All().Where(n => n != name).Distinct().ToArray());
}

internal sealed record Decision(ModelName Name, ModelName Candidate, string Evidence);
internal sealed record Presence(string Scope, int Absences, DateTimeOffset Seen);
internal sealed record Baseline(int Count, DateTimeOffset Accepted);

internal sealed record Managed(string Provider, string Route, string? Credential, string Fingerprint,
    ModelName Name, DateTimeOffset Since, Presence? Presence = null, DateTimeOffset? LastVerified = null,
    string? Status = null, bool AutoBlocked = false, string? Review = null);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ActionKind>))]
internal enum ActionKind { Add, Adopt, Rename, Release, Enable, Disable, Remove, Sync, AutoDisable, CreateKey, UpdateKey }

// Contains only the approved nonsecret subset. Never serialize an inventory row or HTTP response.
internal sealed record Pending(ActionKind Action, string Target, string Provider, string? Credential,
    DateTimeOffset Started, Managed? Owner = null, string? Alias = null, bool? Blocked = null,
    Dictionary<string, JsonElement>? Fields = null, Dictionary<string, string>? Siblings = null, Decision? Decision = null);

internal sealed class State
{
    public required int Version { get; init; }
    public required string Scope { get; init; }
    public Dictionary<string, Association> Associations { get; init; } = [];
    public Dictionary<string, Managed> Deployments { get; init; } = [];
    public Dictionary<string, Decision> Decisions { get; init; } = [];
    public Dictionary<string, Pending> Pending { get; init; } = [];
    public Dictionary<string, Baseline> Baselines { get; init; } = [];
    public DateTimeOffset? LastSync { get; set; }

    public Association For(ProviderDefinition provider) =>
        Associations.GetValueOrDefault(provider.Id) ?? new(provider.Credential, []);

    public bool Connected(ProviderDefinition provider, CredentialList credentials)
    {
        var link = For(provider);
        return !link.Disconnected && credentials.Status(link.Primary) == Access.Verified;
    }

    public static string Evidence(Offering candidate) => Disk.Hash(JsonSerializer.Serialize(new
    {
        candidate.Model.Id, candidate.Model.Title, candidate.Model.Developer,
        candidate.Model.Weights, candidate.Model.BaseModel, candidate.Dynamic, candidate.Variants
    }));

    public Offering Apply(Offering candidate)
    {
        if (!Decisions.TryGetValue(candidate.Key, out var decision)) return candidate;
        var name = decision.Name;
        bool agrees = candidate.Name.Id == name.Id && candidate.Name.Title == name.Title;
        bool changed = decision.Evidence != Evidence(candidate) ||
            (!candidate.Name.Provisional || candidate.Evidence.StartsWith("Conflicting", StringComparison.Ordinal))
            && !agrees && decision.Candidate != candidate.Name;
        if (agrees && !candidate.Name.Provisional) name = name with { Provisional = false };
        return candidate with
        {
            Name = name, Group = agrees ? candidate.Group : name.Id,
            ConfirmIdentity = changed, Suggested = changed ? candidate.Name : null,
            Evidence = changed ? "Review saved identity · " + candidate.Evidence : "Accepted · " + candidate.Evidence
        };
    }

    public static State Empty(Settings settings) => new() { Version = 1, Scope = settings.Scope };

    private static bool Valid(ModelName name) => name != null && ModelName.Valid(name.Id, name.Title);
    private static bool Valid(Managed row) => row != null && ProviderManifest.IsId(row.Provider)
        && Deployment.ValidIdentity(row.Route) && row.Fingerprint.Length == 64 && Valid(row.Name)
        && (row.Credential == null || NamedCredential.Valid(row.Credential))
        && (row.Presence == null || row.Presence.Absences >= 0 && row.Presence.Scope.Length == 64);

    private void Validate(Settings settings)
    {
        if (Version != 1 || Scope != settings.Scope
            || Associations.Any(p => !ProviderManifest.IsId(p.Key) || p.Value == null || p.Value.All().Any(n => !NamedCredential.Valid(n)))
            || Deployments.Any(p => !Deployment.ValidIdentity(p.Key) || !Valid(p.Value))
            || Decisions.Any(p => p.Value == null || !Valid(p.Value.Name) || !Valid(p.Value.Candidate))
            || Baselines.Any(p => p.Value == null || p.Value.Count < 1)
            || Pending.Any(p => p.Value == null || !Enum.IsDefined(p.Value.Action)
                || !ProviderManifest.IsId(p.Value.Provider) || !Deployment.ValidIdentity(p.Value.Target)
                || p.Value.Owner != null && !Valid(p.Value.Owner)
                || p.Value.Fields?.Keys.Any(f => !Metadata.Fields.ContainsKey(f)) == true))
            throw new JsonException();
    }

    public static State Load(Settings settings)
    {
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(settings.StateFile), Disk.Json) ?? throw new JsonException();
            state.Validate(settings);
            return state;
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return Empty(settings); }
        catch (Exception e) when (e is JsonException or NullReferenceException or ArgumentException)
        {
            throw new ConfigurationError("Invalid or incompatible state. Restore a backup or move it aside and adopt again.");
        }
    }

    public void Save(Settings settings)
    {
        Validate(settings);
        Disk.Write(settings.StateFile, JsonSerializer.Serialize(this, Disk.Json) + "\n");
    }
}
