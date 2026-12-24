using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Authoring.Domain;

namespace Isolation.Tests.Api;

/// <summary>
/// The inputs a generated script of one project is registered from. The script id in the content is derived with the
/// production rule (linked as source), so a probe that changes the case still sends a self-consistent registration and
/// is refused for the case, not for its marker.
/// </summary>
public sealed record ScriptRegistration(Guid Org, Guid Project, int VersionNo, string RevisionHash)
{
    /// <summary>The register body for <paramref name="caseId"/> with <paramref name="source"/> under the marker line.</summary>
    public JsonObject Body(Guid caseId, string source = "// isolation first\n")
    {
        var marker = GeneratedScriptIdentityRules.MarkerPrefix;
        var scriptId = Derive(caseId, marker + "x\n" + source).ScriptId;
        var content = marker + scriptId.ToString("D") + "\n" + source;

        return new JsonObject
        {
            ["manual_test_case_id"] = caseId.ToString("D"),
            ["manual_test_case_version_no"] = VersionNo,
            ["environment_key"] = IsolationWorld.EnvironmentKey,
            ["environment_revision_hash"] = RevisionHash,
            ["content"] = content,
            ["content_hash"] = Derive(caseId, content).ContentHash,
            ["steps"] = new JsonArray
            {
                new JsonObject
                {
                    ["no"] = 1, ["binding_state"] = "unbound", ["reason"] = "ambiguous_match", ["source"] = "none",
                },
            },
        };
    }

    private GeneratedScriptIdentity Derive(Guid caseId, string content) =>
        GeneratedScriptIdentityRules.Derive(
            Org, Project, caseId, VersionNo, IsolationWorld.EnvironmentKey, RevisionHash, content);
}

/// <summary>
/// Two generated scripts of the project's approved case through the context and register routes, so the list pages at
/// limit 1 and the detail probes name a real row.
/// </summary>
internal static class GeneratedScriptSeed
{
    internal static async Task<(ScriptRegistration Registration, IReadOnlyList<Guid> ScriptIds)> SeedAsync(
        Func<string, JsonObject, HttpStatusCode, Task<JsonElement>> post,
        Guid org,
        Guid project,
        Guid caseId)
    {
        var route = $"/v1/projects/{project:D}/generated-scripts";
        var context = await post($"{route}/context", ContextBody(caseId), HttpStatusCode.OK).ConfigureAwait(false);
        var registration = new ScriptRegistration(
            org,
            project,
            context.GetProperty("manual_case").GetProperty("version_no").GetInt32(),
            context.GetProperty("environment").GetProperty("revision_hash").GetString()
                ?? throw new InvalidOperationException($"seed: the script context of project {project} has no revision hash"));

        List<Guid> ids = [];
        foreach (var source in new[] { "// isolation first\n", "// isolation second\n" })
        {
            var created = await post(route, registration.Body(caseId, source), HttpStatusCode.Created).ConfigureAwait(false);
            ids.Add(created.GetProperty("script_id").GetGuid());
        }

        return (registration, ids);
    }

    internal static JsonObject ContextBody(Guid caseId) => new()
    {
        ["manual_test_case_id"] = caseId.ToString("D"),
        ["environment_key"] = IsolationWorld.EnvironmentKey,
    };
}
