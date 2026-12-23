using System.Text.Json;
using System.Text.Json.Serialization;

namespace Litectl;

internal sealed record Association(string Primary, string[] Alternatives, bool Disconnected = false)
{
    public IEnumerable<string> All() => Alternatives.Prepend(Primary);
    public Association Select(string name) => new(name, All().Where(n => n != name).Distinct().ToArray());
}

internal sealed record Decision(ModelName Name, ModelName Candidate, string Evidence, bool KeepLab = false)
{
    public bool IsOverride() => KeepLab || Name.Id != Candidate.Id || Name.Title != Candidate.Title;
}
internal sealed record Presence(string Scope, int Absences, DateTimeOffset Seen);
internal sealed record Baseline(int Count, DateTimeOffset Accepted);

internal sealed record ProviderBlock(string Provider, string Fingerprint);
internal sealed record Exclusion(string Fingerprint, string? Provider);

internal sealed record SyncRecord(string Provider, string Route, string? Credential, string Fingerprint,
    ModelName? Name, DateTimeOffset Since, Presence? Presence = null, DateTimeOffset? LastVerified = null,
    string? Status = null, bool AutoBlocked = false, string? Review = null,
    DateTimeOffset? OutageBlockedAt = null, string? MissingScope = null);

[JsonConverter(typeof(JsonStringEnumConverter<ActionKind>))]
internal enum ActionKind
{
    Add, Rename, Enable, Disable, Remove, Sync, AutoDisable, CreateKey, UpdateKey,
    PauseModel, ResumeModel, Path, OutageDisable, OutageRecover, CatalogDisable,
    [JsonStringEnumMemberName("Adopt")] LegacyAdopt // Only for recovery of interrupted beta 1 writes.
}

// Contains only the approved nonsecret subset. Never serialize an inventory row or HTTP response.
internal sealed record Pending(ActionKind Action, string Target, string Provider, string? Credential,
    DateTimeOffset Started, [property: JsonPropertyName("owner")] SyncRecord? History = null, string? Alias = null, bool? Blocked = null,
    Dictionary<string, JsonElement>? Fields = null, Dictionary<string, string>? Siblings = null, Decision? Decision = null,
    string? Fingerprint = null);

internal sealed class State
{
    public required int Version { get; set; }
    public required string Scope { get; init; }
    public Dictionary<string, Association> Associations { get; init; } = [];
    public Dictionary<string, SyncRecord> Deployments { get; init; } = [];
    public Dictionary<string, Exclusion> Exclusions { get; set; } = null!;
    public Dictionary<string, string> LabMappings { get; init; } = [];
    public Dictionary<string, Decision> Decisions { get; init; } = [];
    public Dictionary<string, ProviderBlock> ProviderBlocks { get; init; } = [];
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

    public static bool ValidLabs(Dictionary<string, string> labs) =>
        labs.All(pair => ModelName.Valid(pair.Key + "/x", "x") && ModelName.Valid(pair.Value + "/x", "x")
            && !labs.ContainsKey(pair.Value));

    public string MapLab(string id)
    {
        int slash = id.IndexOf('/');
        return slash > 0 && LabMappings.TryGetValue(id[..slash], out var lab) ? lab + id[slash..] : id;
    }

    // Store the underlying name so changing a lab preference never creates route overrides.
    public Decision Remember(Offering candidate, ModelName selected)
    {
        bool keepLab = !candidate.Dynamic && selected.Id != MapLab(selected.Id);
        if (!candidate.Dynamic && selected.Id == MapLab(candidate.Name.Id))
            selected = selected with { Id = candidate.Name.Id };
        else if (!candidate.Dynamic && Decisions.TryGetValue(candidate.Key, out var existing)
            && selected.Id == MapLab(existing.Name.Id))
            selected = selected with { Id = existing.Name.Id };
        return new(selected, candidate.Name, Evidence(candidate), keepLab);
    }

    public Offering Apply(Offering candidate)
    {
        var offer = Saved(candidate);
        if (offer.Dynamic) return offer;
        var name = offer.Name;
        bool custom = Decisions.TryGetValue(candidate.Key, out var saved) && saved.IsOverride();
        // Share only unambiguous exact registry identities, never inferred slugs or base weights.
        if (!custom && !candidate.Name.Provisional && !candidate.ConfirmIdentity && offer.Suggested == null)
        {
            var matches = Decisions.Values.Where(d => d.IsOverride() && !d.KeepLab && !d.Candidate.Provisional
                && d.Candidate.Id == candidate.Name.Id).Select(d => (d.Name.Id, d.Name.Title)).Distinct().Take(2).ToArray();
            if (matches.Length == 1)
                name = new(matches[0].Id, matches[0].Title);
            if (matches.Length > 1)
                return offer with { ConfirmIdentity = true, Suggested = candidate.Name, Evidence = "Conflicting model overrides" };
        }
        var id = saved?.KeepLab == true ? name.Id : MapLab(name.Id);
        var group = saved?.KeepLab == true ? id : name.Id == candidate.Name.Id && !candidate.Name.Provisional ? MapLab(candidate.Group)
            : name.Id != candidate.Name.Id ? id : offer.Group;
        return offer with
        {
            Name = name with { Id = id }, Group = group,
            GroupTitle = name.Title == candidate.Name.Title ? candidate.GroupTitle : null,
            SourceLab = saved?.KeepLab == true ? null : name.Id.Split('/')[0],
            Suggested = offer.Suggested is { } next ? next with { Id = MapLab(next.Id) } : null
        };
    }

    public bool Equivalent(ModelName previous, ModelName next) => previous.Title == next.Title &&
        (previous.Id == next.Id || MapLab(previous.Id) == MapLab(next.Id));

    private Offering Saved(Offering candidate)
    {
        if (!Decisions.TryGetValue(candidate.Key, out var decision)) return candidate;
        var name = decision.Name;
        bool agrees = Equivalent(candidate.Name, name);
        bool changed = decision.Evidence != Evidence(candidate) || !decision.IsOverride() &&
            (!candidate.Name.Provisional || candidate.Evidence.StartsWith("Conflicting", StringComparison.Ordinal))
            && !agrees && decision.Candidate != candidate.Name;
        if (agrees && !candidate.Name.Provisional) name = candidate.Name;
        return candidate with
        {
            Name = name, Group = agrees ? candidate.Group : name.Id,
            ConfirmIdentity = changed, Suggested = changed ? candidate.Name : null,
            Evidence = changed ? "Review saved identity · " + candidate.Evidence : decision.IsOverride() ? "Model override" : candidate.Evidence
        };
    }

    public static State Empty(Settings settings) => new() { Version = 2, Scope = settings.Scope, Exclusions = [] };

    public void Exclude(Deployment row, string? provider)
    {
        Deployments.Remove(row.Id);
        Exclusions[row.Id] = new(Routes.Fingerprint(row), provider);
    }

    public void Forget(string id)
    {
        Deployments.Remove(id);
        Exclusions.Remove(id);
        ProviderBlocks.Remove(id);
    }

    private static bool Valid(ModelName name) => name != null && ModelName.Valid(name.Id, name.Title);
    private static bool Valid(SyncRecord row) => row != null && ProviderManifest.IsId(row.Provider)
        && Deployment.ValidIdentity(row.Route) && row.Fingerprint.Length == 64 && (row.Name == null || Valid(row.Name))
        && (row.Credential == null || NamedCredential.Valid(row.Credential))
        && (row.OutageBlockedAt == null || row.AutoBlocked && row.OutageBlockedAt != default(DateTimeOffset))
        && (row.MissingScope == null || row.OutageBlockedAt != null && row.MissingScope.Length == 64)
        && (row.Presence == null || row.Presence.Absences >= 0 && row.Presence.Scope.Length == 64);

    internal void Validate(Settings settings)
    {
        if (Version != 2 || Scope != settings.Scope || LabMappings == null || !ValidLabs(LabMappings) || Exclusions == null
            || Exclusions.Any(p => !Deployment.ValidIdentity(p.Key) || p.Value == null || p.Value.Fingerprint.Length != 64
                || p.Value.Provider != null && !ProviderManifest.IsId(p.Value.Provider) || Deployments.ContainsKey(p.Key))
            || Associations.Any(p => !ProviderManifest.IsId(p.Key) || p.Value == null || p.Value.All().Any(n => !NamedCredential.Valid(n)))
            || Deployments.Any(p => !Deployment.ValidIdentity(p.Key) || !Valid(p.Value))
            || Decisions.Any(p => p.Value == null || !Valid(p.Value.Name) || !Valid(p.Value.Candidate))
            || Baselines.Any(p => p.Value == null || p.Value.Count < 1)
            || ProviderBlocks.Any(p => !Deployment.ValidIdentity(p.Key) || !ProviderManifest.IsId(p.Value.Provider)
                || p.Value.Fingerprint.Length != 64 || Associations.GetValueOrDefault(p.Value.Provider)?.Disconnected != true)
            || Pending.Any(p => p.Value == null || !Enum.IsDefined(p.Value.Action)
                || !Deployment.ValidIdentity(p.Value.Target)
                || !ProviderManifest.IsId(p.Value.Provider) && !(p.Value.Action == ActionKind.Remove && p.Value.Provider == "")
                || p.Value.Fingerprint != null && p.Value.Fingerprint.Length != 64
                || p.Value.Action is not (ActionKind.Remove or ActionKind.CreateKey or ActionKind.UpdateKey)
                    && (p.Value.Fields == null || p.Value.History == null && p.Value.Fingerprint == null)
                || p.Value.Action == ActionKind.CatalogDisable && p.Value.History?.Presence == null
                || p.Value.History != null && !Valid(p.Value.History)
                || p.Value.Fields?.Keys.Any(f => !Metadata.Fields.ContainsKey(f)) == true))
            throw new JsonException();
    }

    public static State Load(Settings settings)
    {
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(settings.StateFile), Disk.Json) ?? throw new JsonException();
            // The first beta recorded accepted names and availability, but had no opt-out list.
            // Upgrade in memory. A read or dry run never rewrites the operator's file.
            if (state.Version == 1)
            {
                if (state.Deployments.Values.Any(h => h.Name == null)) throw new JsonException();
                state.Exclusions ??= [];
                state.Version = 2;
            }
            state.Validate(settings);
            return state;
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return Empty(settings); }
        catch (Exception e) when (e is JsonException or NullReferenceException or ArgumentException)
        {
            throw new ConfigurationError("Invalid or incompatible state. Restore the settings and state backup before syncing.");
        }
    }

    public void Save(Settings settings)
    {
        Validate(settings);
        Disk.Write(settings.StateFile, JsonSerializer.Serialize(this, Disk.Json) + "\n");
    }
}
