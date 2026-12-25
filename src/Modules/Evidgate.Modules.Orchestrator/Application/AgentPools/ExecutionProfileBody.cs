using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Releases;
using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>An accepted profile: the text to store (without the project list) and the projects it names.</summary>
internal sealed record ExecutionProfileFields(string Profile, IReadOnlyList<Guid> ProjectIds);

/// <summary>
/// Reads the <c>execution_profile</c> member of a pool body. The members that become job document members are
/// validated by the job document schema and secret rules, so a profile the store accepts builds a document it accepts.
/// </summary>
internal static class ExecutionProfileBody
{
    internal const string Path = "/execution_profile";

    private const string Invalid = "invalid_value";
    private const string CapabilityMismatch = "capability_mismatch";

    private const string ProjectsMember = "project_ids";
    private const string PlatformMember = "platform";

    private static readonly string[] Members =
    [
        ProjectsMember, "repo", "engine", PlatformMember, "side_effecting", "queue_timeout_s", "execution_timeout_s",
        "limits", "secret_refs", "artifact_policy", "prepare",
    ];

    internal static (ExecutionProfileFields? Fields, Error? Error) Read(
        JsonElement element,
        CapabilityDocument pool,
        ContractSchemaSet schemas)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return (null, Refuse(string.Empty, "invalid_type"));
        }

        if (UnstorableJsonText.HasUnstorableText(element))
        {
            return (null, Refuse(string.Empty, Invalid));
        }

        if (ReleaseBody.Members(element, Members, null) is { } closed)
        {
            return (null, Refused([.. closed.Details!.Select(detail => detail with { Path = Path + detail.Path })]));
        }

        foreach (var member in Members)
        {
            if (!element.TryGetProperty(member, out _))
            {
                return (null, Refuse("/" + member, "required"));
            }
        }

        if (ReadProjects(element.GetProperty(ProjectsMember)) is not { } projects)
        {
            return (null, Refuse("/" + ProjectsMember, Invalid));
        }

        var platformElement = element.GetProperty(PlatformMember);
        if (platformElement.ValueKind != JsonValueKind.String
            || platformElement.GetString() is not { } platform
            || !pool.Platforms.Contains(platform, StringComparer.Ordinal))
        {
            return (null, Refuse("/" + PlatformMember, CapabilityMismatch));
        }

        return Build(element, platform, projects, pool, schemas);
    }

    private static (ExecutionProfileFields? Fields, Error? Error) Build(
        JsonElement element,
        string platform,
        IReadOnlyList<Guid> projects,
        CapabilityDocument pool,
        ContractSchemaSet schemas)
    {
        byte[] canonical;
        try
        {
            canonical = JobSpecCodec.Canonicalize(Document(element));
        }
        catch (Exception exception) when (exception is JsonException or JsonCanonicalizationException or ArgumentException)
        {
            // A repeated member name, for one. The path is empty: no value may travel in the error.
            return (null, Refuse(string.Empty, Invalid));
        }

        var verdict = schemas.Validate(JobSpecCodec.SchemaKey, canonical);
        if (!verdict.IsValid)
        {
            return (null, Refused([.. JobSpecRules.SchemaDetails(verdict).Select(Prefixed)]));
        }

        if (JobSpecCodec.Deserialize(canonical) is not { } spec)
        {
            return (null, Refuse(string.Empty, Invalid));
        }

        var secrets = JobSpecRules.SecretDetails(spec);
        if (secrets.Count > 0)
        {
            return (null, Refused([.. secrets.Select(Prefixed)]));
        }

        if (!string.Equals(spec.Engine.Family, pool.EngineFamily, StringComparison.Ordinal))
        {
            return (null, Refuse("/engine/family", CapabilityMismatch));
        }

        if (!string.Equals(spec.Engine.Version, pool.EngineVersion, StringComparison.Ordinal))
        {
            return (null, Refuse("/engine/version", CapabilityMismatch));
        }

        var profile = new ExecutionProfile(
            spec.Repo, spec.Engine, platform, spec.SideEffecting, spec.QueueTimeoutS, spec.ExecutionTimeoutS,
            spec.Limits, spec.SecretRefs, spec.ArtifactPolicy, spec.Prepare);
        return (new ExecutionProfileFields(JobSpecCodec.Write(profile), projects), null);
    }

    /// <summary>A whole job document of the profile's members, with placeholders where a run would supply the value.</summary>
    private static string Document(JsonElement element)
    {
        var placeholder = new ExecutionProfile(
                string.Empty, new(string.Empty, string.Empty, string.Empty), string.Empty, false, 0, 0, new(0, 0), [],
                new([], 0, [], string.Empty), [])
            .ToJobSpec(Guid.Empty, new string('0', 40), Guid.Empty, "sha256:" + new string('0', 64), Guid.Empty);

        var document = new StringBuilder("{");
        using var run = JsonDocument.Parse(JobSpecCodec.Write(placeholder));
        foreach (var member in run.RootElement.EnumerateObject())
        {
            var value = element.TryGetProperty(member.Name, out var chosen) ? chosen : member.Value;
            document.Append(document.Length > 1 ? "," : string.Empty)
                .Append('"').Append(member.Name).Append("\":").Append(value.GetRawText());
        }

        return document.Append('}').ToString();
    }

    private static List<Guid>? ReadProjects(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array
            || element.GetArrayLength() is < 1 or > ExecutionProfile.MaxProjects)
        {
            return null;
        }

        var projects = new List<Guid>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var id) || projects.Contains(id))
            {
                return null;
            }

            projects.Add(id);
        }

        return projects;
    }

    private static ErrorDetail Prefixed(ErrorDetail detail) => detail with { Path = Path + detail.Path };

    private static Error Refuse(string path, string reason) => Refused([new ErrorDetail(Path + path, reason)]);

    internal static Error Refused(IReadOnlyList<ErrorDetail> details) =>
        Error.Invalid("the execution profile is not valid", details);
}
