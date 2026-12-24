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
    /// <param name="bound">When true the one step is bound with a locator and a passing pre-action check, so approval is allowed.</param>
    public JsonObject Body(Guid caseId, string source = "// isolation first\n", bool bound = false)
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
            ["steps"] = new JsonArray { bound ? BoundStep() : UnboundStep() },
        };
    }

    private static JsonObject UnboundStep() => new()
    {
        ["no"] = 1,
        ["binding_state"] = "unbound",
        ["reason"] = "ambiguous_match",
        ["source"] = "none",
    };

    private static JsonObject BoundStep() => new()
    {
        ["no"] = 1,
        ["binding_state"] = "bound",
        ["source"] = "rules",
        ["locator"] = new JsonObject { ["strategy"] = "role", ["value"] = "button", ["name"] = "Save" },
        ["pre_action_check"] = new JsonObject
        {
            ["exists"] = true,
            ["unique"] = true,
            ["visible"] = true,
            ["enabled"] = true,
        },
    };

    private GeneratedScriptIdentity Derive(Guid caseId, string content) =>
        GeneratedScriptIdentityRules.Derive(
            Org, Project, caseId, VersionNo, IsolationWorld.EnvironmentKey, RevisionHash, content);
}

/// <summary>
/// Three generated scripts of the project's approved case through the context and register routes, so the list pages at
/// limit 1 and the detail, content and approve probes name a real row. Two carry an unbound step; the third has one
/// bound step, so the approve control has a script the server accepts (approval refuses unbound steps).
/// </summary>
internal static class GeneratedScriptSeed
{
    internal static async Task<(ScriptRegistration Registration, IReadOnlyList<Guid> ScriptIds, Guid ApprovableScriptId, string ApprovableContentHash, Guid ApprovedScriptId)> SeedAsync(
        Func<string, JsonObject, HttpStatusCode, Task<JsonElement>> post,
        Func<Guid, string, Task<JsonElement>> approve,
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

        var approvableBody = registration.Body(caseId, "// isolation bound\n", bound: true);
        var approvable = await post(route, approvableBody, HttpStatusCode.Created).ConfigureAwait(false);
        var approvableHash = approvableBody["content_hash"]!.GetValue<string>();

        var approvedBody = registration.Body(caseId, "// isolation approved\n", bound: true);
        var approved = await post(route, approvedBody, HttpStatusCode.Created).ConfigureAwait(false);
        var approvedScript = approved.GetProperty("script_id").GetGuid();
        await approve(approvedScript, approvedBody["content_hash"]!.GetValue<string>()).ConfigureAwait(false);

        return (registration, ids, approvable.GetProperty("script_id").GetGuid(), approvableHash, approvedScript);
    }

    internal static JsonObject ContextBody(Guid caseId) => new()
    {
        ["manual_test_case_id"] = caseId.ToString("D"),
        ["environment_key"] = IsolationWorld.EnvironmentKey,
    };
}
