using System.Text.Json.Nodes;

namespace Isolation.Tests.Api;

/// <summary>
/// Custom role profiles: create and list, one profile and its version timeline, and the platform template catalogue.
/// A profile of another tenant, another project or a random id is refused identically; the caller's own seeded profile
/// is the positive control of the object reads.
/// </summary>
public static partial class IsolationRouteCases
{
    private static IEnumerable<RouteCase> RoleProfileCases()
    {
        yield return ProjectCase("GET", "/v1/projects/{p}/role-profiles",
            p => new(HttpMethod.Get, $"/v1/projects/{p}/role-profiles?limit=1"), list: true, ownControl: true);

        yield return ProjectCase("POST", "/v1/projects/{p}/role-profiles",
            p => new(HttpMethod.Post, $"/v1/projects/{p}/role-profiles", RoleProfileCreateBody()));

        yield return ObjectCaseWith("GET", "/v1/projects/{p}/role-profiles/{id}", p => [("profile", p.RoleProfileId)],
            (id, p) => new(HttpMethod.Get, $"/v1/projects/{p.Id}/role-profiles/{id}"), (_, _) => [],
            own: p => new(HttpMethod.Get, $"/v1/projects/{p.Id}/role-profiles/{p.RoleProfileId}"));

        yield return ObjectCaseWith("PUT", "/v1/projects/{p}/role-profiles/{id}", p => [("profile", p.RoleProfileId)],
            (id, p) => new(HttpMethod.Put, $"/v1/projects/{p.Id}/role-profiles/{id}", RoleProfileSaveBody(), IfMatch: "\"1\""),
            (_, _) => []);

        yield return ObjectCaseWith("GET", "/v1/projects/{p}/role-profiles/{id}/versions",
            p => [("profile", p.RoleProfileId)],
            (id, p) => new(HttpMethod.Get, $"/v1/projects/{p.Id}/role-profiles/{id}/versions"), (_, _) => [],
            own: p => new(HttpMethod.Get, $"/v1/projects/{p.Id}/role-profiles/{p.RoleProfileId}/versions"));

        yield return HeaderCase("GET", "/v1/role-prompt-templates",
            _ => new(HttpMethod.Get, "/v1/role-prompt-templates?limit=1"),
            ownOrg: (route, w) => OwnObject(route, "own org answers 200", OrgBAdmin(w),
                new(HttpMethod.Get, "/v1/role-prompt-templates?limit=1")));
    }

    private static JsonObject RoleProfileContent() => new()
    {
        ["name"] = "Isolation profile",
        ["description"] = string.Empty,
        ["language"] = "en",
        ["style_instructions"] = string.Empty,
        ["allowed_output_kinds"] = new JsonArray("checklist"),
    };

    private static JsonObject RoleProfileCreateBody() => new()
    {
        ["content"] = RoleProfileContent(),
        ["reason"] = null,
    };

    private static JsonObject RoleProfileSaveBody() => new()
    {
        ["content"] = RoleProfileContent(),
        ["retired"] = false,
        ["reason"] = null,
    };
}
