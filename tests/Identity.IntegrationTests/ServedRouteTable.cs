using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Identity.IntegrationTests;

/// <summary>
/// One <c>/v1</c> route the real host serves, with the permission its OpenAPI operation
/// declares (02.2.1-T3, AC3/AC4): an upper-case HTTP method, a normalised route template
/// (<c>{x:guid}</c> → <c>{x}</c>) and the spec's <c>x-permission</c> value — a catalogue
/// code, <c>none</c> or <c>authenticated</c>.
/// </summary>
/// <remarks>
/// Equality is ordinal on all three parts, so the served set and the classified set
/// compare as sets. The template is normalised in the constructor, so a hand-built
/// instance (a test naming one route) compares equal to the served one.
/// </remarks>
internal sealed record ServedRoute
{
    /// <summary>Builds a route, normalising the method and the template.</summary>
    public ServedRoute(string Method, string Template, string Permission)
    {
        this.Method = Method.ToUpperInvariant();
        this.Template = ServedRouteTable.NormaliseTemplate(Template);
        this.Permission = Permission;
    }

    /// <summary>Upper-case HTTP method.</summary>
    public string Method { get; }

    /// <summary>The normalised template, always starting with <c>/v1</c>.</summary>
    public string Template { get; }

    /// <summary>The spec's <c>x-permission</c> for this method + path.</summary>
    public string Permission { get; }

    /// <summary>"POST /v1/orgs/{o}".</summary>
    public override string ToString() => Method + " " + Template;
}

/// <summary>
/// Every <c>/v1</c> route the real host serves, read from its
/// <see cref="EndpointDataSource"/>s (never a hand list), each paired with the
/// <c>x-permission</c> its operation declares in <c>contracts/openapi.yaml</c>
/// (02.2.1-T3, AC3/AC4).
/// </summary>
/// <remarks>
/// <para>
/// The served side is the same source <c>tests/Isolation.Tests/Api/ServedRouteInventory</c>
/// reads: one entry per <see cref="IHttpMethodMetadata"/> method of every
/// <see cref="RouteEndpoint"/> under <c>/v1</c>. The spec side is read by indentation,
/// the approach <c>PolicyPermissionContractTests</c> and <c>OpenApiRouteInventory</c>
/// use (path keys at indent 2, methods at 4, an operation's fields at 6), with
/// <c>servers[0].url</c> (<c>/v1</c>) prefixed to each path.
/// </para>
/// <para>
/// A served route the spec does not declare throws, naming it — the classification
/// gate. Every served route must be classified, so the spec and the host cannot drift
/// apart silently (the isolation suite carries the matching allowlist, now empty).
/// </para>
/// </remarks>
internal static class ServedRouteTable
{
    /// <summary>The version prefix every route carries.</summary>
    internal const string VersionPrefix = "/v1";

    /// <summary>The <c>x-permission</c> of an operation that needs no permission.</summary>
    internal const string NoPermission = "none";

    /// <summary>The <c>x-permission</c> of an operation that needs only an authenticated caller.</summary>
    internal const string Authenticated = "authenticated";

    private static readonly HashSet<string> Methods = new(StringComparer.Ordinal)
    {
        "get", "put", "post", "patch", "delete", "head", "options", "trace",
    };

    /// <summary>
    /// Served routes deliberately absent from the spec, each with the recorded reason the
    /// classification cites. Mirrors the isolation suite's own allowlist.
    /// </summary>
    internal static readonly Dictionary<(string Method, string Template), string> ServedNotInSpec = new();

    /// <summary>The <c>/v1</c> routes of every endpoint data source registered in <paramref name="services"/>.</summary>
    /// <exception cref="InvalidOperationException">A served route is absent from the spec and not allowlisted.</exception>
    public static IReadOnlyList<ServedRoute> From(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var spec = SpecPermissions();
        var routes = new HashSet<ServedRoute>();

        foreach (var endpoint in services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints))
        {
            if (endpoint is not RouteEndpoint route)
            {
                continue;
            }

            var template = NormaliseTemplate(PatternText(route.RoutePattern));
            if (!IsVersioned(template))
            {
                continue;
            }

            var methods = route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods is null || methods.Count == 0)
            {
                continue;
            }

            foreach (var method in methods)
            {
                var upper = method.ToUpperInvariant();
                if (!spec.TryGetValue((upper, template), out var permission))
                {
                    if (!ServedNotInSpec.TryGetValue((upper, template), out var reason))
                    {
                        throw new InvalidOperationException(
                            $"served route {upper} {template} is absent from contracts/openapi.yaml; "
                            + "classify it in the spec or record it in ServedRouteTable.ServedNotInSpec");
                    }

                    // The recorded reason is the classification's justification, not a
                    // throwaway: the exclusion-list assertions cite it, so an empty one is a
                    // broken classification and fails here rather than passing silently.
                    if (string.IsNullOrWhiteSpace(reason))
                    {
                        throw new InvalidOperationException(
                            $"served route {upper} {template} is allowlisted in ServedRouteTable.ServedNotInSpec "
                            + "without a reason");
                    }

                    permission = NoPermission;
                }

                routes.Add(new ServedRoute(upper, template, permission));
            }
        }

        var ordered = routes.ToList();
        ordered.Sort(static (left, right) =>
        {
            var byTemplate = string.CompareOrdinal(left.Template, right.Template);
            return byTemplate != 0 ? byTemplate : string.CompareOrdinal(left.Method, right.Method);
        });
        return ordered;
    }

    /// <summary>True for a method that mutates state (the viewer deny matrix's scope).</summary>
    internal static bool IsMutating(string method) =>
        method is "POST" or "PUT" or "PATCH" or "DELETE";

    /// <summary>
    /// True when a route carries no catalogue permission a caller could be denied for: the
    /// spec's <c>none</c> or <c>authenticated</c>, or a served route recorded in
    /// <see cref="ServedNotInSpec"/> (classified <c>none</c>). The viewer and ci_producer
    /// exclusion sets are derived from this, never from a hand list, so a route that
    /// changes its <c>x-permission</c> moves in or out of the matrix by itself.
    /// </summary>
    internal static bool IsUnpermissioned(ServedRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);

        return route.Permission is NoPermission or Authenticated
            || ServedNotInSpec.ContainsKey((route.Method, route.Template));
    }

    /// <summary>
    /// The recorded reason <paramref name="route"/> is absent from the spec, or null when
    /// the spec declares it. The exclusion-list assertions cite it, so a classification
    /// cannot be recorded without a justification.
    /// </summary>
    internal static string? NotInSpecReason(ServedRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);

        return ServedNotInSpec.TryGetValue((route.Method, route.Template), out var reason) ? reason : null;
    }

    /// <summary>True for <c>/v1</c> and <c>/v1/…</c> (never <c>/v10</c>).</summary>
    internal static bool IsVersioned(string template) =>
        string.Equals(template, VersionPrefix, StringComparison.Ordinal)
        || template.StartsWith(VersionPrefix + "/", StringComparison.Ordinal);

    /// <summary>
    /// Leading slash, no doubled or trailing slash, and every <c>{…}</c> parameter reduced
    /// to its name (constraints after <c>:</c>, defaults after <c>=</c> and the optional
    /// <c>?</c> are dropped).
    /// </summary>
    internal static string NormaliseTemplate(string template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        var text = template.Trim();
        var result = new StringBuilder(text.Length + 1);
        result.Append('/');

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '{')
            {
                var close = text.IndexOf('}', i);
                if (close < 0)
                {
                    throw new ArgumentException($"unbalanced '{{' in route template '{template}'", nameof(template));
                }

                var content = text[(i + 1)..close];
                var nameEnd = content.IndexOfAny([':', '=', '?']);
                var name = nameEnd < 0 ? content : content[..nameEnd];
                if (name.Length == 0)
                {
                    throw new ArgumentException($"empty parameter in route template '{template}'", nameof(template));
                }

                result.Append('{').Append(name).Append('}');
                i = close;
            }
            else if (c == '/')
            {
                if (result[^1] != '/')
                {
                    result.Append('/');
                }
            }
            else
            {
                result.Append(c);
            }
        }

        if (result.Length > 1 && result[^1] == '/')
        {
            result.Length--;
        }

        return result.ToString();
    }

    /// <summary>The pattern's raw text, or the text rebuilt from its segments.</summary>
    private static string PatternText(RoutePattern pattern)
    {
        if (!string.IsNullOrWhiteSpace(pattern.RawText))
        {
            return pattern.RawText;
        }

        var text = new StringBuilder();
        foreach (var segment in pattern.PathSegments)
        {
            text.Append('/');
            foreach (var part in segment.Parts)
            {
                switch (part)
                {
                    case RoutePatternLiteralPart literal:
                        text.Append(literal.Content);
                        break;
                    case RoutePatternSeparatorPart separator:
                        text.Append(separator.Content);
                        break;
                    case RoutePatternParameterPart parameter:
                        text.Append('{').Append(parameter.IsCatchAll ? "*" : string.Empty).Append(parameter.Name).Append('}');
                        break;
                    default:
                        throw new InvalidOperationException($"unknown route pattern part '{part.GetType().Name}'");
                }
            }
        }

        return text.Length == 0 ? "/" : text.ToString();
    }

    /// <summary>Every operation of <c>contracts/openapi.yaml</c>, keyed by (upper-case method, normalised template).</summary>
    private static Dictionary<(string Method, string Template), string> SpecPermissions()
    {
        var path = Path.Combine(RepoRoot(), "contracts", "openapi.yaml");
        var lines = File.ReadAllLines(path);
        var prefix = ServerPrefix(lines, path);
        var permissions = new Dictionary<(string, string), string>(EqualityComparer<(string, string)>.Default);

        var pathsLine = TopLevelKey(lines, "paths")
            ?? throw new InvalidOperationException($"{path}: no top-level 'paths:' block");
        var end = SectionEnd(lines, pathsLine + 1);

        string? currentPath = null;
        string? currentMethod = null;
        for (var i = pathsLine + 1; i < end; i++)
        {
            var line = lines[i];
            if (IsBlank(line))
            {
                continue;
            }

            var indent = IndentOf(line);
            if (indent > 6)
            {
                // Inside an operation, a path-level parameter list or a block scalar body.
                continue;
            }

            if (indent == 2)
            {
                currentPath = TryKey(line, 2, out var key) && key.StartsWith('/') ? key : null;
                currentMethod = null;
                continue;
            }

            if (indent == 4)
            {
                currentMethod = TryKey(line, 4, out var key) && Methods.Contains(key) ? key : null;
                continue;
            }

            if (indent == 6 && currentPath is not null && currentMethod is not null
                && TryKey(line, 6, out var field) && string.Equals(field, "x-permission", StringComparison.Ordinal))
            {
                var value = InlineValue(line);
                if (value.Length > 0)
                {
                    permissions[(currentMethod.ToUpperInvariant(), NormaliseTemplate(prefix + currentPath))] = value;
                }
            }
        }

        return permissions;
    }

    /// <summary>The single <c>servers[0].url</c>; spec paths are relative to it.</summary>
    private static string ServerPrefix(string[] lines, string source)
    {
        var serversLine = TopLevelKey(lines, "servers")
            ?? throw new InvalidOperationException($"{source}: no top-level 'servers:' block");
        var end = SectionEnd(lines, serversLine + 1);

        for (var i = serversLine + 1; i < end; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                trimmed = trimmed[2..].TrimStart();
            }

            if (!trimmed.StartsWith("url:", StringComparison.Ordinal))
            {
                continue;
            }

            var url = trimmed["url:".Length..].Trim().Trim('\'', '"');
            if (url.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            {
                url = absolute.AbsolutePath;
            }

            var prefix = NormaliseTemplate(url);
            return string.Equals(prefix, VersionPrefix, StringComparison.Ordinal)
                ? prefix
                : throw new InvalidOperationException($"{source}:{i + 1}: servers[0].url is '{url}'; expected '{VersionPrefix}'");
        }

        throw new InvalidOperationException($"{source}: 'servers:' has no url");
    }

    private static int? TopLevelKey(string[] lines, string name)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            if (TryKey(lines[i], 0, out var key) && string.Equals(key, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>Index one past the last line of a top-level section (the next non-blank line at indent 0).</summary>
    private static int SectionEnd(string[] lines, int start)
    {
        for (var i = start; i < lines.Length; i++)
        {
            if (!IsBlank(lines[i]) && IndentOf(lines[i]) == 0)
            {
                return i;
            }
        }

        return lines.Length;
    }

    /// <summary>Reads the key of a mapping line at exactly <paramref name="indent"/>.</summary>
    private static bool TryKey(string line, int indent, out string key)
    {
        key = string.Empty;
        var trimmed = line.TrimStart(' ');
        if (trimmed.Length == 0 || trimmed[0] is '#' or '-' || IndentOf(line) != indent)
        {
            return false;
        }

        // A key ends at the first colon followed by a space or the line end: a custom-method
        // path such as `/x/changes:apply:` carries a colon inside the key itself.
        var colon = -1;
        for (var at = line.IndexOf(':', indent); at >= 0; at = line.IndexOf(':', at + 1))
        {
            if (at + 1 >= line.Length || line[at + 1] == ' ')
            {
                colon = at;
                break;
            }
        }

        if (colon < 0)
        {
            return false;
        }

        key = line[indent..colon].Trim();
        if (key.Length >= 2 && key[0] is '\'' or '"' && key[^1] == key[0])
        {
            key = key[1..^1];
        }

        return key.Length > 0;
    }

    /// <summary>The text after a key's colon, without a trailing comment.</summary>
    private static string InlineValue(string line)
    {
        var colon = line.IndexOf(':', IndentOf(line));
        var value = colon < 0 ? string.Empty : line[(colon + 1)..].Trim();
        return value.StartsWith('#') ? string.Empty : value;
    }

    private static int IndentOf(string line)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ')
        {
            indent++;
        }

        return indent;
    }

    private static bool IsBlank(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length == 0 || trimmed[0] == '#';
    }

    /// <summary>The directory holding <c>Evidgate.slnx</c>, found by walking up from the test output directory.</summary>
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Evidgate.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"Evidgate.slnx not found above '{AppContext.BaseDirectory}'");
    }
}

/// <summary>One request a probe sends: the verb, the URL, an optional JSON body and the edge headers.</summary>
/// <param name="Method">The verb.</param>
/// <param name="Url">The path and query.</param>
/// <param name="Body">The JSON body, if any.</param>
/// <param name="IfMatch">The <c>If-Match</c> value, if the route's optimistic concurrency needs it.</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> value, if the route's idempotency stage needs it.</param>
/// <param name="Bearer">The bearer token, when the probe presents a real minted credential.</param>
/// <param name="Claims">The claim set a <see cref="ServicePrincipalProbeFactory"/> host runs the request as.</param>
internal sealed record RouteRequest(
    HttpMethod Method,
    string Url,
    JsonNode? Body = null,
    string? IfMatch = null,
    string? IdempotencyKey = null,
    string? Bearer = null,
    IReadOnlyList<string>? Claims = null);

/// <summary>
/// The ids a <see cref="RouteRequest"/> builder substitutes into a route's path and body.
/// <see cref="OrgId"/> and <see cref="ProjectId"/> are the seeded tenant; the rest may be
/// fresh GUIDs, because authorization precedes every lookup on the routes the matrix
/// probes (a denied request never reaches the handler).
/// </summary>
internal sealed record RouteRequestContext(
    Guid OrgId,
    Guid ProjectId,
    Guid MembershipId,
    Guid RoleId,
    Guid CaseId,
    Guid SuiteId,
    Guid SuiteRevisionId,
    Guid CaseRevisionId,
    Guid EnvironmentRevisionId,
    Guid PolicyRevisionId,
    Guid ManifestId,
    Guid WaiverId,
    Guid QuarantineId,
    Guid IngestTokenId,
    Guid ApiTokenId,
    Guid WebhookEndpointId,
    Guid RunId,
    Guid NodeId,
    Guid ItemId,
    Guid ManualCaseId,
    Guid RequirementId,
    Guid AuthoringVersionId,
    Guid FixtureId)
{
    /// <summary>The seeded tenant plus fresh ids for everything else.</summary>
    internal static RouteRequestContext Fresh(Guid orgId, Guid projectId) => new(
        orgId,
        projectId,
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7());
}

/// <summary>
/// The per-route request builder table (02.2.1-T3): one entry per served route, keyed by
/// (method, template), each producing a request that is VALID for the route — the path ids
/// filled in, a JSON body the route's FluentValidation validator accepts, an
/// <c>Idempotency-Key</c> on a mutation and <c>If-Match: "1"</c> where the route's
/// optimistic concurrency needs it. A served route with no entry fails the classification
/// gate (<c>ViewerDenyMatrixTests.Every_Served_Route_Is_Classified</c>), and an entry for a
/// route the host no longer serves fails it too.
/// </summary>
internal static class RouteRequests
{
    /// <summary>
    /// A token with the contract's shape (<c>evgi_&lt;12-char prefix&gt;_&lt;43-char secret&gt;</c>,
    /// <c>InviteTokenFormat</c>) but no matching row: the invite staging route of 02.3.1-T2 validates the
    /// shape only, so this request is the one it accepts.
    /// </summary>
    private const string InviteTokenProbe =
        "evgi_probe1234567_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    // Shape-valid only: no document with this hash is released, so the sign-up start refuses it.
    private static JsonObject AcceptedDocumentProbe() =>
        new() { ["version"] = "0.0", ["sha256"] = new string('0', 64), ["language"] = "en" };

    /// <summary>Every classified route and how to build its request.</summary>
    internal static Dictionary<(string Method, string Template), Func<RouteRequestContext, RouteRequest>> All { get; } =
        Build();

    /// <summary>The request for <paramref name="route"/>.</summary>
    /// <exception cref="InvalidOperationException">The route has no builder entry.</exception>
    internal static RouteRequest Build(ServedRoute route, RouteRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(context);

        return All.TryGetValue((route.Method, route.Template), out var builder)
            ? builder(context)
            : throw new InvalidOperationException(
                $"no request builder is classified for {route.Method} {route.Template}; "
                + "add it to RouteRequests.All");
    }

    private static Dictionary<(string Method, string Template), Func<RouteRequestContext, RouteRequest>> Build()
    {
        var builders = new Dictionary<(string, string), Func<RouteRequestContext, RouteRequest>>(EqualityComparer<(string, string)>.Default);

        void Add(string method, string template, Func<RouteRequestContext, RouteRequest> builder) =>
            builders[(method, ServedRouteTable.NormaliseTemplate(template))] = builder;

        // ---- Tenancy -----------------------------------------------------------------------------------------
        Add("POST", "/v1/orgs", _ => new(HttpMethod.Post, "/v1/orgs",
            new JsonObject { ["name"] = "Probe Org", ["slug"] = "probe-org" }, IdempotencyKey: Key()));
        Add("GET", "/v1/orgs", _ => new(HttpMethod.Get, "/v1/orgs"));
        Add("GET", "/v1/orgs/{o}", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}"));
        Add("PATCH", "/v1/orgs/{o}", ctx => new(HttpMethod.Patch, $"/v1/orgs/{ctx.OrgId}",
            new JsonObject { ["name"] = "Probe Org" }, IfMatch: "\"1\""));
        Add("GET", "/v1/orgs/{o}/notification-preferences", ctx => new(HttpMethod.Get,
            $"/v1/orgs/{ctx.OrgId}/notification-preferences"));
        Add("PUT", "/v1/orgs/{o}/notification-preferences", ctx => new(HttpMethod.Put,
            $"/v1/orgs/{ctx.OrgId}/notification-preferences",
            new JsonObject { ["category"] = "quota_warning", ["enabled"] = true }, IfMatch: "\"0\""));
        Add("POST", "/v1/orgs/{o}/projects", ctx => new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/projects",
            new JsonObject { ["name"] = "Probe", ["slug"] = "probe" }, IdempotencyKey: Key()));
        Add("GET", "/v1/orgs/{o}/projects", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/projects"));
        Add("GET", "/v1/projects/{p}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}"));
        Add("PATCH", "/v1/projects/{p}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}",
            new JsonObject { ["name"] = "Probe" }, IfMatch: "\"1\""));

        // ---- Membership --------------------------------------------------------------------------------------
        Add("POST", "/v1/orgs/{o}/memberships", ctx => new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/memberships",
            new JsonObject { ["email"] = "probe@example.test", ["roles"] = new JsonArray() }, IdempotencyKey: Key()));
        Add("GET", "/v1/orgs/{o}/memberships", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/memberships"));
        Add("GET", "/v1/orgs/{o}/memberships/{m}", ctx =>
            new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}"));
        Add("PATCH", "/v1/orgs/{o}/memberships/{m}", ctx =>
            new(HttpMethod.Patch, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}",
                new JsonObject { ["status"] = "removed" }, IfMatch: "\"1\""));
        Add("DELETE", "/v1/orgs/{o}/memberships/{m}", ctx =>
            new(HttpMethod.Delete, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}", IfMatch: "\"1\""));
        Add("POST", "/v1/orgs/{o}/memberships/{m}/roles", ctx =>
            new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}/roles",
                new JsonObject { ["role_id"] = ctx.RoleId.ToString() }, IdempotencyKey: Key()));
        Add("POST", "/v1/orgs/{o}/memberships/{m}/resend", ctx =>
            new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}/resend"));
        Add("POST", "/v1/orgs/{o}/memberships/{m}/cancel-invite", ctx =>
            new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}/cancel-invite"));
        Add("DELETE", "/v1/orgs/{o}/memberships/{m}/roles/{r}", ctx =>
            new(HttpMethod.Delete, $"/v1/orgs/{ctx.OrgId}/memberships/{ctx.MembershipId}/roles/{ctx.RoleId}", IfMatch: "\"1\""));

        // ---- Identity ----------------------------------------------------------------------------------------
        Add("GET", "/v1/me/permissions", _ => new(HttpMethod.Get, "/v1/me/permissions"));
        Add("GET", "/v1/permissions", _ => new(HttpMethod.Get, "/v1/permissions"));
        Add("GET", "/v1/roles", _ => new(HttpMethod.Get, "/v1/roles"));
        Add("POST", "/v1/roles", _ => new(HttpMethod.Post, "/v1/roles",
            new JsonObject { ["code"] = "probe_role", ["name"] = "Probe", ["permissions"] = new JsonArray("case:read") },
            IdempotencyKey: Key()));
        Add("PATCH", "/v1/roles/{r}", ctx => new(HttpMethod.Patch, $"/v1/roles/{ctx.RoleId}",
            new JsonObject { ["name"] = "Probe" }, IfMatch: "\"1\""));

        // ---- Audit -------------------------------------------------------------------------------------------
        Add("GET", "/v1/orgs/{o}/audit", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/audit"));
        Add("GET", "/v1/orgs/{o}/audit/export", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/audit/export"));

        // ---- Security events (SecurityEventEndpoints.cs:55-66; 11.5.1-T5.2) ---------------------------------
        Add("GET", "/v1/orgs/{o}/security-events", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/security-events"));

        // ---- Usage (UsageEndpoints.cs): the period's counters, org-wide and for the named project -------------
        Add("GET", "/v1/orgs/{o}/usage/summary", ctx =>
            new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/usage/summary?project_id={ctx.ProjectId}"));

        // ---- AI credit (AiCreditEndpoints.cs): the org's credit position and this month's use per project -----
        Add("GET", "/v1/orgs/{o}/ai-credit", ctx =>
            new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/ai-credit"));

        // ---- CI admin ----------------------------------------------------------------------------------------
        Add("POST", "/v1/projects/{p}/ingest-tokens", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/ingest-tokens",
            new JsonObject { ["name"] = "probe" }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/ingest-tokens", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/ingest-tokens"));
        Add("POST", "/v1/ingest-tokens/{t}/rotate", ctx => new(HttpMethod.Post, $"/v1/ingest-tokens/{ctx.IngestTokenId}/rotate",
            IdempotencyKey: Key()));
        Add("DELETE", "/v1/ingest-tokens/{t}", ctx => new(HttpMethod.Delete, $"/v1/ingest-tokens/{ctx.IngestTokenId}", IfMatch: "\"1\""));

        // ---- API tokens ---------------------------------------------------------------------------------------
        Add("POST", "/v1/projects/{p}/api-tokens", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/api-tokens",
            new JsonObject
            {
                ["name"] = "probe",
                ["permissions"] = new JsonArray("run:read"),
                ["expires_at"] = DateTimeOffset.UtcNow.AddDays(30).ToString("O"),
            }));
        Add("GET", "/v1/projects/{p}/api-tokens", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/api-tokens"));
        Add("DELETE", "/v1/api-tokens/{t}", ctx => new(HttpMethod.Delete, $"/v1/api-tokens/{ctx.ApiTokenId}"));

        Add("POST", "/v1/projects/{p}/webhook-endpoints", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/webhook-endpoints",
            new JsonObject { ["url"] = $"https://93.184.216.34/{ctx.WebhookEndpointId}" }));
        Add("GET", "/v1/projects/{p}/webhook-endpoints", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/webhook-endpoints"));
        Add("GET", "/v1/projects/{p}/webhook-endpoints/{e}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/webhook-endpoints/{ctx.WebhookEndpointId}"));
        Add("PATCH", "/v1/projects/{p}/webhook-endpoints/{e}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}/webhook-endpoints/{ctx.WebhookEndpointId}",
            new JsonObject { ["state"] = "disabled" }, IfMatch: "\"1\""));
        Add("DELETE", "/v1/projects/{p}/webhook-endpoints/{e}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/webhook-endpoints/{ctx.WebhookEndpointId}"));
        Add("GET", "/v1/projects/{p}/webhook-deliveries", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/webhook-deliveries"));

        // ---- Support grants (SupportGrantEndpoints.cs; 02.8.1 §5) ---------------------------------------------
        // The tenant's approve, revoke and list. The openapi /support-grants request route is the operator's and is not
        // mapped, and a fresh grant id is a valid probe because authorization precedes the lookup.
        Add("POST", "/v1/support-grants/{g}/approve", _ =>
            new(HttpMethod.Post, $"/v1/support-grants/{Guid.CreateVersion7()}/approve", IdempotencyKey: Key()));
        Add("POST", "/v1/support-grants/{g}/revoke", _ =>
            new(HttpMethod.Post, $"/v1/support-grants/{Guid.CreateVersion7()}/revoke", IdempotencyKey: Key()));
        Add("GET", "/v1/orgs/{o}/support-grants", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/support-grants"));

        // ---- Drafts (DraftEndpoints.cs; 03.6.1) ---------------------------------------------------------------
        // The collection is project-scoped; the two object routes resolve the draft's own project. A fresh draft id is
        // a valid probe because the viewer's refusal is decided before the lookup (and an authorized 404 is not the
        // 403 this matrix asserts).
        Add("POST", "/v1/projects/{p}/drafts", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/drafts",
            DraftBody(), IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/drafts", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/drafts"));
        Add("GET", "/v1/drafts/{d}", _ => new(HttpMethod.Get, $"/v1/drafts/{Guid.CreateVersion7()}"));
        Add("PATCH", "/v1/drafts/{d}", _ => new(HttpMethod.Patch, $"/v1/drafts/{Guid.CreateVersion7()}",
            DraftUpdateBody(), IfMatch: "\"1\""));

        // ---- Template registry (TemplateEndpoints.cs; 03.5.1) -------------------------------------------------
        // Both routes are org-level and read-only. A fresh template id is a valid probe because authorization
        // precedes the lookup, so the refusal matrix never depends on a seeded row.
        Add("GET", "/v1/templates", _ => new(HttpMethod.Get, "/v1/templates"));
        Add("GET", "/v1/templates/{t}", _ => new(HttpMethod.Get, $"/v1/templates/{Guid.CreateVersion7()}"));

        // ---- CI token exchange (pre-tenant) ------------------------------------------------------------------
        Add("POST", "/v1/ci/token", _ => new(HttpMethod.Post, "/v1/ci/token",
            new JsonObject { ["ingest_token"] = "egt_probe" }));

        // ---- Service identities (0195) -----------------------------------------------------------------------
        // A denied caller never reaches the body validator or the pool lookup, so the body is valid and the pool a
        // fresh id; the DELETE target is a fresh id for the same reason.
        Add("GET", "/v1/orgs/{o}/service-identities", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/service-identities?limit=1"));
        Add("POST", "/v1/orgs/{o}/service-identities", ctx => new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/service-identities",
            new JsonObject { ["name"] = "probe", ["pool_id"] = Guid.CreateVersion7().ToString("D") }));
        Add("DELETE", "/v1/service-identities/{s}", _ => new(HttpMethod.Delete, $"/v1/service-identities/{Guid.CreateVersion7()}"));
        Add("POST", "/v1/service-identities/{s}/rotate", _ => new(HttpMethod.Post,
            $"/v1/service-identities/{Guid.CreateVersion7()}/rotate", new JsonObject(), IdempotencyKey: Key()));

        // ---- Agent token exchange (0195, pre-tenant): the signed assertion is its credential ------------------
        Add("POST", "/v1/agents/token", _ => new(HttpMethod.Post, "/v1/agents/token", new JsonObject { ["assertion"] = "probe" }));
        Add("POST", "/v1/hosted-workers/token", _ => new(HttpMethod.Post, "/v1/hosted-workers/token",
            new JsonObject { ["assertion"] = "probe" }));

        // ---- Agent job routes (0198): only an agent token holds their permissions, so every caller here is
        // refused before a job or a lease is looked up.
        Add("POST", "/v1/agents/jobs/claim", _ => new(HttpMethod.Post, "/v1/agents/jobs/claim", IdempotencyKey: Key()));
        Add("POST", "/v1/hosted-workers/jobs/claim",
            _ => new(HttpMethod.Post, "/v1/hosted-workers/jobs/claim", IdempotencyKey: Key()));
        Add("POST", "/v1/jobs/{j}/heartbeat", _ => new(HttpMethod.Post, $"/v1/jobs/{Guid.CreateVersion7()}/heartbeat",
            new JsonObject { ["lease_id"] = Guid.CreateVersion7().ToString("D"), ["epoch"] = 1 }));

        // ---- Federated login (LoginEndpoints.cs, 02.3.1-T1.1: pre-tenant, x-permission 'none') ---------------
        // This host configures no provider credential and no public base URL, so both routes answer the typed
        // 503 `unavailable`; the builders only have to be shape-valid: `google` is a registered route value and
        // the code/state pair is what a refused callback carries (the pending-login cookie is absent here).
        // The provider list is anonymous and answers 200 from configuration alone (this host configures none).
        Add("GET", "/v1/auth/providers", _ => new(HttpMethod.Get, "/v1/auth/providers"));
        Add("GET", "/v1/auth/oidc/{provider}/start", _ => new(HttpMethod.Get, "/v1/auth/oidc/google/start"));
        Add("GET", "/v1/auth/oidc/{provider}/callback", _ =>
            new(HttpMethod.Get, "/v1/auth/oidc/google/callback?code=probe&state=probe"));

        // ---- Invite staging + explicit linking (02.3.1-T2: pre-tenant, x-permission 'none') -------------------
        // 'none' keeps all five out of the viewer and ci_producer matrices, so the builders only have to be
        // shape-valid: a token with the contract's shape, a registered provider route value for {provider}, and
        // the bodiless answers of the staged-link cookie (none of these hosts mints a session).
        Add("POST", "/v1/auth/invite-token", _ => new(HttpMethod.Post, "/v1/auth/invite-token",
            new JsonObject { ["invite_token"] = InviteTokenProbe }));
        Add("POST", "/v1/auth/sign-up", _ => new(HttpMethod.Post, "/v1/auth/sign-up",
            new JsonObject { ["terms"] = AcceptedDocumentProbe(), ["privacy"] = AcceptedDocumentProbe() }));
        Add("POST", "/v1/auth/magic-link/request", _ => new(HttpMethod.Post, "/v1/auth/magic-link/request",
            new JsonObject { ["email"] = "member@example.test" }));
        Add("POST", "/v1/auth/magic-link/verify", _ => new(HttpMethod.Post, "/v1/auth/magic-link/verify",
            new JsonObject { ["token"] = new string('A', 43) }));
        Add("POST", "/v1/auth/link/{provider}", _ => new(HttpMethod.Post, "/v1/auth/link/google"));
        Add("GET", "/v1/auth/link/pending", _ => new(HttpMethod.Get, "/v1/auth/link/pending"));
        Add("DELETE", "/v1/auth/link/pending", _ => new(HttpMethod.Delete, "/v1/auth/link/pending"));
        Add("POST", "/v1/auth/link/confirm", _ => new(HttpMethod.Post, "/v1/auth/link/confirm"));

        // ---- Session management and logout (02.3.2: pre-tenant, x-permission 'none') -------------------------
        // 'none' keeps all five out of the viewer and ci_producer matrices, so the builders only have to be
        // shape-valid: the list and the four bodiless mutations carry no body, and the two revokes address a
        // fresh id (both answer not_found for an unknown, foreign or other-org row — never a body).
        Add("GET", "/v1/auth/sessions", _ => new(HttpMethod.Get, "/v1/auth/sessions"));
        Add("DELETE", "/v1/auth/sessions/{s}", _ =>
            new(HttpMethod.Delete, $"/v1/auth/sessions/{Guid.CreateVersion7()}"));
        Add("POST", "/v1/auth/sessions/revoke-all", _ =>
            new(HttpMethod.Post, "/v1/auth/sessions/revoke-all"));
        Add("POST", "/v1/auth/users/{u}/sessions/revoke-all", _ =>
            new(HttpMethod.Post, $"/v1/auth/users/{Guid.CreateVersion7()}/sessions/revoke-all"));
        Add("POST", "/v1/auth/logout", _ => new(HttpMethod.Post, "/v1/auth/logout"));

        // ---- The account's own profile (02.3.1-T3: pre-tenant, x-permission 'none') --------------------------
        // Neither template carries an id, so the builders are shape-only: the read names nothing, and the write
        // sends one locale with a version the route would reject before any body member is judged.
        Add("GET", "/v1/me", _ => new(HttpMethod.Get, "/v1/me"));
        Add("PATCH", "/v1/me", _ => new(HttpMethod.Patch, "/v1/me"));

        // ---- Catalog -----------------------------------------------------------------------------------------
        Add("GET", "/v1/projects/{p}/cases", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/cases"));
        Add("GET", "/v1/cases/{c}", ctx => new(HttpMethod.Get, $"/v1/cases/{ctx.CaseId}"));
        Add("PATCH", "/v1/cases/{c}", ctx => new(HttpMethod.Patch, $"/v1/cases/{ctx.CaseId}",
            new JsonObject { ["name"] = "Probe" }, IfMatch: "\"1\""));
        Add("PATCH", "/v1/projects/{p}/cases/{c}", ctx => new(HttpMethod.Patch,
            $"/v1/projects/{ctx.ProjectId}/cases/{ctx.CaseId}", new JsonObject { ["requirement_ref"] = "REQ-1" }));
        Add("GET", "/v1/cases/{c}/revisions", ctx => new(HttpMethod.Get, $"/v1/cases/{ctx.CaseId}/revisions"));
        Add("POST", "/v1/projects/{p}/suites", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/suites",
            new JsonObject { ["name"] = "Probe", ["slug"] = "probe" }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/suites", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/suites"));
        Add("GET", "/v1/suites/{s}", ctx => new(HttpMethod.Get, $"/v1/suites/{ctx.SuiteId}"));
        Add("POST", "/v1/suites/{s}/revisions", ctx => new(HttpMethod.Post, $"/v1/suites/{ctx.SuiteId}/revisions",
            new JsonObject
            {
                ["members"] = new JsonArray(new JsonObject { ["case_revision_id"] = ctx.CaseRevisionId.ToString() }),
            },
            IdempotencyKey: Key()));
        Add("GET", "/v1/suite-revisions/{r}", ctx => new(HttpMethod.Get, $"/v1/suite-revisions/{ctx.SuiteRevisionId}"));
        Add("GET", "/v1/suite-revisions/{r}/diff", ctx =>
            new(HttpMethod.Get, $"/v1/suite-revisions/{ctx.SuiteRevisionId}/diff?against={ctx.SuiteRevisionId}"));
        Add("GET", "/v1/suite-revisions/{r}/execution-plan", ctx =>
            new(HttpMethod.Get, $"/v1/suite-revisions/{ctx.SuiteRevisionId}/execution-plan"));

        // Fixtures: the create recipe is the closed create body with the mandatory key, so a granted caller reaches
        // the command; the detail and the revision append address a fresh fixture id, so a granted call answers 404
        // and the matrix only asserts the authorization outcome.
        Add("POST", "/v1/projects/{p}/fixtures", ctx => new(HttpMethod.Post,
            $"/v1/projects/{ctx.ProjectId}/fixtures",
            new JsonObject
            {
                ["fixture_key"] = "probe-fixture",
                ["seed_version"] = "v1",
                ["body_ref"] = "fixtures/probe.json",
            },
            IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/fixtures", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/fixtures"));
        Add("GET", "/v1/fixtures/{f}", ctx => new(HttpMethod.Get, $"/v1/fixtures/{ctx.FixtureId}"));
        Add("POST", "/v1/fixtures/{f}/revisions", ctx => new(HttpMethod.Post,
            $"/v1/fixtures/{ctx.FixtureId}/revisions",
            new JsonObject { ["seed_version"] = "v2", ["body_ref"] = "fixtures/probe-v2.json" },
            IdempotencyKey: Key()));

        // ---- Orchestrator ------------------------------------------------------------------------------------
        Add("POST", "/v1/projects/{p}/manifests", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/manifests",
            Manifest(ctx), IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/runs", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/runs",
            Run(ctx), IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/releases", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/releases"));
        Add("GET", "/v1/projects/{p}/runs", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/runs"));
        Add("POST", "/v1/projects/{p}/hosted-runs", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/hosted-runs",
            new JsonObject { ["manifest_id"] = Guid.CreateVersion7().ToString() }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/hosted-origins", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/hosted-origins"));
        Add("POST", "/v1/projects/{p}/hosted-origins", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/hosted-origins",
            new JsonObject { ["origin"] = "https://probe.example.com" }, IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/hosted-origins/{origin}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/hosted-origins/{Guid.CreateVersion7()}"));
        Add("GET", "/v1/projects/{p}/runs/decision-counts", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/runs/decision-counts"));
        Add("POST", "/v1/projects/{p}/environments/{e}/revisions", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/environments/staging/revisions", Environment(), IdempotencyKey: Key()));
        Add("GET", "/v1/environment-revisions/{id}", ctx =>
            new(HttpMethod.Get, $"/v1/environment-revisions/{ctx.EnvironmentRevisionId}"));
        Add("GET", "/v1/runs/{r}", ctx => new(HttpMethod.Get, $"/v1/runs/{ctx.RunId}"));
        // F52 (S143): the run's attempts page. The seeded run has no case_attempt row, so the recipe is a clean 200
        // with an empty page — the route needs no producer to be exercisable.
        Add("GET", "/v1/runs/{r}/attempts", ctx => new(HttpMethod.Get, $"/v1/runs/{ctx.RunId}/attempts"));
        // The run's evidence-revision page: the seeded run has no evidence_revision row, so the recipe is a clean 200
        // with an empty page — the route needs no frozen revision to be exercisable.
        Add("GET", "/v1/runs/{run_id}/evidence-revisions", ctx =>
            new(HttpMethod.Get, $"/v1/runs/{ctx.RunId}/evidence-revisions"));
        // The run's decision: the seeded run has no evaluation row, so the recipe is the pending body — clean 200, and
        // the route needs no verdict to be exercisable.
        Add("GET", "/v1/runs/{r}/decision", ctx => new(HttpMethod.Get, $"/v1/runs/{ctx.RunId}/decision"));
        // The run's file page: a clean 200 whether or not the seeded run holds a file.
        Add("GET", "/v1/runs/{r}/artifacts", ctx => new(HttpMethod.Get, $"/v1/runs/{ctx.RunId}/artifacts"));
        // The run's report page: the seeded run has no raw_report row, so the recipe is a clean 200 with an empty page.
        Add("GET", "/v1/runs/{r}/reports", ctx => new(HttpMethod.Get, $"/v1/runs/{ctx.RunId}/reports"));
        // The report comparison: the seeded run has no raw_report row and no served route creates one, so the report
        // id is a fresh one and the route answers 404 not_found — the matrix only reads the authorization outcome.
        Add("GET", "/v1/runs/{r}/reports/{report_id}/comparison", ctx => new(HttpMethod.Get,
            $"/v1/runs/{ctx.RunId}/reports/{Guid.CreateVersion7()}/comparison"));

        // The release create/read pair. The create recipe is the closed body of `release-create`
        // (`name`, optional `state`, and one `components` entry naming the seeded environment revision) with the
        // mandatory key, so a granted caller reaches the command; the read addresses a fresh id, so a granted call
        // answers 404 `not_found` and the matrix only asserts the authorization outcome.
        Add("POST", "/v1/projects/{p}/releases", ctx => new(HttpMethod.Post,
            $"/v1/projects/{ctx.ProjectId}/releases", ReleaseCreate(ctx), IdempotencyKey: Key()));
        Add("GET", "/v1/releases/{id}", _ => new(HttpMethod.Get, $"/v1/releases/{Guid.CreateVersion7()}"));
        Add("GET", "/v1/releases/{id}/decision", _ => new(HttpMethod.Get, $"/v1/releases/{Guid.CreateVersion7()}/decision"));
        // The explicit bind addresses the release in the path and the run in the body, both fresh here, so a granted
        // caller reaches the visibility probe and answers the 404 `not_found` the matrix classifies; nothing is
        // created, and the recipe never becomes an oracle over an existing release or run.
        Add("POST", "/v1/releases/{id}/runs", _ => new(HttpMethod.Post, $"/v1/releases/{Guid.CreateVersion7()}/runs",
            new JsonObject { ["run_id"] = Guid.CreateVersion7().ToString() }, IdempotencyKey: Key()));

        // 05.3.2-T1: the finalize route is the events route's twin — a resolved member session reaches the C2 pipeline's
        // `event:write` gate, which answers the matrix's 403, so the recipe uses a fresh run id and a shape-valid body:
        // nothing is created for a random id, and the recipe never becomes an oracle over an existing run. The route is
        // an idempotent command, so it carries a key like every other mutation: without one the pipeline answers 400
        // before the handler, and a caller that does hold `event:write` would never reach the gate it exercises.
        Add("POST", "/v1/runs/{r}/finalize", _ => new(HttpMethod.Post, $"/v1/runs/{Guid.CreateVersion7()}/finalize",
            new JsonObject
            {
                ["producer_id"] = "shard-1",
                ["shard"] = 1,
                ["last_sequence"] = 0,
                ["count"] = 0,
                ["manifest_hash"] = "sha256:" + new string('a', 64),
            },
            IdempotencyKey: Key()));

        // 05.4.1-T1: cancel is a command on the run named in the path. Like finalize, the recipe uses a fresh run
        // id so nothing is created, and a key because the route is an idempotent command; a ci_producer can never
        // hold run:cancel (outside the service-role ceiling), so the target run is never resolved.
        Add("POST", "/v1/runs/{r}/cancel", _ => new(HttpMethod.Post, $"/v1/runs/{Guid.CreateVersion7()}/cancel",
            new JsonObject { ["reason"] = "probe" }, IdempotencyKey: Key()));

        // 05.5.1: rerun is an idempotent command on the run in the path; a fresh run id and key keep the probe
        // side-effect free, and run:create (outside the service-role ceiling) refuses the service caller first.
        Add("POST", "/v1/runs/{r}/rerun", _ => new(HttpMethod.Post, $"/v1/runs/{Guid.CreateVersion7()}/rerun",
            new JsonObject { ["rerun_scope"] = "full" }, IdempotencyKey: Key()));

        // The reprocess route is a command on the run named in the path, and its body names a report of that run. The
        // recipe uses fresh ids, so a granted caller answers the one 404 `not_found` and nothing is created; the key is
        // mandatory because the route is an idempotent command, and `run:create` decides the gate before any read.
        Add("POST", "/v1/runs/{r}/reprocess", _ => new(HttpMethod.Post, $"/v1/runs/{Guid.CreateVersion7()}/reprocess",
            new JsonObject
            {
                ["raw_report_id"] = Guid.CreateVersion7().ToString(),
                ["parser_version"] = "1.1.0",
            },
            IdempotencyKey: Key()));

        // ---- Policy ------------------------------------------------------------------------------------------
        Add("POST", "/v1/projects/{p}/policies", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/policies",
            new JsonObject { ["flaky_budget"] = 0 }, IdempotencyKey: Key()));
        Add("GET", "/v1/policies/{id}", ctx => new(HttpMethod.Get, $"/v1/policies/{ctx.PolicyRevisionId}"));
        Add("GET", "/v1/policies/{id}/revisions", ctx => new(HttpMethod.Get, $"/v1/policies/{ctx.PolicyRevisionId}/revisions"));
        Add("POST", "/v1/projects/{p}/policy-activation", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/policy-activation",
            new JsonObject { ["policy_revision_id"] = ctx.PolicyRevisionId.ToString("D") }, IdempotencyKey: Key()));
        // F18's two reads: no body, no Idempotency-Key and no If-Match (a denied caller never reaches a lookup).
        Add("GET", "/v1/projects/{p}/policy-activation", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/policy-activation"));
        Add("GET", "/v1/projects/{p}/policies/head", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/policies/head"));

        // ---- Waivers -----------------------------------------------------------------------------------------
        Add("POST", "/v1/waivers", ctx => new(HttpMethod.Post, "/v1/waivers", Waiver(ctx), IdempotencyKey: Key()));
        Add("POST", "/v1/waivers/{w}/approve", ctx => new(HttpMethod.Post, $"/v1/waivers/{ctx.WaiverId}/approve", IdempotencyKey: Key()));
        Add("POST", "/v1/waivers/{w}/revoke", ctx => new(HttpMethod.Post, $"/v1/waivers/{ctx.WaiverId}/revoke", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/waivers", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/waivers"));

        // ---- Quarantine --------------------------------------------------------------------------------------
        Add("POST", "/v1/quarantine", ctx => new(HttpMethod.Post, "/v1/quarantine", Quarantine(ctx), IdempotencyKey: Key()));
        Add("DELETE", "/v1/quarantine/{q}", ctx => new(HttpMethod.Delete, $"/v1/quarantine/{ctx.QuarantineId}", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/quarantine", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/quarantine"));

        // ---- Agent pools -------------------------------------------------------------------------------------
        // A denied caller never reaches a lookup or the body, so the pool id is a fresh one and the bodies are small.
        Add("GET", "/v1/orgs/{o}/agent-pools", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/agent-pools"));
        Add("POST", "/v1/orgs/{o}/agent-pools", ctx => new(HttpMethod.Post, $"/v1/orgs/{ctx.OrgId}/agent-pools",
            new JsonObject { ["pool_key"] = "probe", ["concurrency_cap"] = 1 }, IdempotencyKey: Key()));
        Add("GET", "/v1/orgs/{o}/agent-pools/{pool}", ctx => new(HttpMethod.Get, $"/v1/orgs/{ctx.OrgId}/agent-pools/{Guid.CreateVersion7()}"));
        Add("PATCH", "/v1/orgs/{o}/agent-pools/{pool}", ctx => new(HttpMethod.Patch, $"/v1/orgs/{ctx.OrgId}/agent-pools/{Guid.CreateVersion7()}",
            new JsonObject { ["state"] = "disabled" }, IfMatch: "\"1\"", IdempotencyKey: Key()));

        // ---- Deploy targets ----------------------------------------------------------------------------------
        // A denied caller never reaches a lookup, so the target id is a fresh one and the PATCH body names one field.
        Add("GET", "/v1/projects/{p}/deploy-targets", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/deploy-targets"));
        Add("POST", "/v1/projects/{p}/deploy-targets", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/deploy-targets",
            new JsonObject { ["name"] = "probe" }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/deploy-targets/{t}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/deploy-targets/{Guid.CreateVersion7()}"));
        Add("PATCH", "/v1/projects/{p}/deploy-targets/{t}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}/deploy-targets/{Guid.CreateVersion7()}",
            new JsonObject { ["order"] = 1 }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/deploy-targets/{t}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/deploy-targets/{Guid.CreateVersion7()}",
            IfMatch: "\"1\"", IdempotencyKey: Key()));

        // ---- Healing (08.6.3-T1) -----------------------------------------------------------------------------
        // The switch routes carry no path id: the read answers the three scope rows of the caller's org, and the
        // write sets the org row (a shape-valid body of the closed `healing-switch-set.v1` schema, with the
        // mandatory Idempotency-Key of 00 §9.1). The matrices only assert the authz outcome.
        Add("GET", "/v1/projects/{p}/incidents", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/incidents"));
        Add("GET", "/v1/incidents/{i}", _ => new(HttpMethod.Get, $"/v1/incidents/{Guid.CreateVersion7()}"));
        Add("GET", "/v1/projects/{p}/healing/candidates", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/healing/candidates"));
        Add("GET", "/v1/healing/candidates/{c}", _ => new(HttpMethod.Get, $"/v1/healing/candidates/{Guid.CreateVersion7()}"));
        Add("GET", "/v1/healing/switch", _ => new(HttpMethod.Get, "/v1/healing/switch"));
        Add("PUT", "/v1/healing/switch", _ => new(HttpMethod.Put, "/v1/healing/switch",
            new JsonObject { ["scope"] = "tenant", ["mode"] = "shadow" }, IdempotencyKey: Key()));
        Add("GET", "/v1/orgs/{o}/healing/optin-requests", ctx => new(HttpMethod.Get,
            $"/v1/orgs/{ctx.OrgId}/healing/optin-requests?limit=1"));
        Add("POST", "/v1/orgs/{o}/healing/optin-requests", ctx => new(HttpMethod.Post,
            $"/v1/orgs/{ctx.OrgId}/healing/optin-requests",
            new JsonObject { ["provider"] = "mock", ["scope"] = new JsonObject { ["all"] = true } }, IdempotencyKey: Key()));
        Add("POST", "/v1/orgs/{o}/healing/optin-requests/{id}/approve", ctx => new(HttpMethod.Post,
            $"/v1/orgs/{ctx.OrgId}/healing/optin-requests/{Guid.CreateVersion7()}/approve",
            new JsonObject { ["test_data_only_acknowledged"] = true }, IdempotencyKey: Key()));
        Add("POST", "/v1/orgs/{o}/healing/optin-requests/{id}/reject", ctx => new(HttpMethod.Post,
            $"/v1/orgs/{ctx.OrgId}/healing/optin-requests/{Guid.CreateVersion7()}/reject",
            new JsonObject { ["reason"] = "probe" }, IdempotencyKey: Key()));
        Add("POST", "/v1/orgs/{o}/healing/optin-requests/{id}/revoke", ctx => new(HttpMethod.Post,
            $"/v1/orgs/{ctx.OrgId}/healing/optin-requests/{Guid.CreateVersion7()}/revoke",
            new JsonObject { ["reason"] = "probe" }, IdempotencyKey: Key()));

        // ---- Evidence ----------------------------------------------------------------------------------------
        Add("POST", "/v1/artifacts/upload-url", _ => new(HttpMethod.Post, "/v1/artifacts/upload-url",
            UploadUrl(), IdempotencyKey: Key()));
        Add("POST", "/v1/artifacts/{a}/complete", _ => new(HttpMethod.Post,
            $"/v1/artifacts/{Guid.CreateVersion7()}/complete", IdempotencyKey: Key()));
        // 06.4.1-T1: the retention pair. Both address a real project id (the probe context's), the read answers
        // the platform defaults, and the write carries the closed two-integer body of `retention_policy`. Neither
        // takes an Idempotency-Key - the upsert is naturally idempotent - so the matrices see the authz outcome
        // (403 for a viewer, for `ci_producer`, and for the own-project write) before any validation.
        Add("GET", "/v1/projects/{p}/retention", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/retention"));
        Add("PUT", "/v1/projects/{p}/retention", ctx => new(HttpMethod.Put, $"/v1/projects/{ctx.ProjectId}/retention",
            new JsonObject { ["artifact_days"] = 14, ["metadata_days"] = 90 }));
        // The sensitivity surface: this host seeds no artifact (upload-url is the only mint and needs a run), so the
        // two reads address a fresh id and answer their one 404; the write carries the closed five-member body of
        // `artifact_kind_policy` and no Idempotency-Key (the upsert is naturally idempotent), so the matrices see the
        // authz outcome before any lookup.
        Add("GET", "/v1/artifacts/{a}", _ => new(HttpMethod.Get, $"/v1/artifacts/{Guid.CreateVersion7()}"));
        Add("GET", "/v1/artifacts/{a}/download-url", _ => new(HttpMethod.Get,
            $"/v1/artifacts/{Guid.CreateVersion7()}/download-url"));
        Add("GET", "/v1/projects/{p}/artifact-kind-policy", ctx => new(HttpMethod.Get,
            $"/v1/projects/{ctx.ProjectId}/artifact-kind-policy"));
        Add("PUT", "/v1/projects/{p}/artifact-kind-policy/{kind}", ctx => new(HttpMethod.Put,
            $"/v1/projects/{ctx.ProjectId}/artifact-kind-policy/screenshot",
            new JsonObject
            {
                ["max_bytes"] = 1_048_576,
                ["media_types"] = new JsonArray("image/png"),
                ["default_sensitivity"] = "normal",
                ["capture_enabled"] = true,
                ["reject_on_secret"] = true,
            }));

        // ---- Ingestion ---------------------------------------------------------------------------------------
        // 04.1.1-T1: the run is addressed in the path, so a fresh id is used - the route answers 404 not_found
        // for an unknown run (never a 403), which is what the viewer and ci-producer matrices expect. The body
        // is a shape-valid one-event batch.
        Add("POST", "/v1/runs/{r}/events", _ => new(HttpMethod.Post, $"/v1/runs/{Guid.CreateVersion7()}/events",
            new JsonObject
            {
                ["events"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["schema_version"] = 1,
                        ["event_id"] = Guid.CreateVersion7().ToString(),
                        ["producer_id"] = "probe-producer",
                        ["sequence"] = 1,
                        ["execution_key"] = new string('a', 64),
                        ["attempt_no"] = 1,
                        ["type"] = "run.log",
                        ["occurred_at"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                        ["ext"] = new JsonObject { ["schema"] = "playwright/1" },
                    },
                },
            }));

        // ---- Authoring (13.1.1-T2 routes 1-5, 7-10, 12-17 and 19; 13.1.1-T3 routes 6, 11, 18, 22-24; the link
        // routes 20, 21 and 25 are T4) -------------------------------------------------------------------------
        // The ids are fresh, so a granted call answers 404/412/422 rather than a body; the matrix only asserts the
        // authz outcome (403 for a denied route, never 403 for a granted one), and a denied call is refused by the
        // pipeline before the body is bound.
        Add("GET", "/v1/projects/{p}/authoring/tree", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/tree"));
        Add("POST", "/v1/projects/{p}/authoring/nodes", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/nodes",
            new JsonObject { ["kind"] = "feature", ["title"] = "probe node" }, IdempotencyKey: Key()));
        Add("PATCH", "/v1/projects/{p}/authoring/nodes/{n}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}/authoring/nodes/{ctx.NodeId}",
            new JsonObject { ["title"] = "probe node" }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/nodes/{n}/reorder", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/nodes/{ctx.NodeId}/reorder",
            // A non-empty, syntactically valid sibling list: `[]` is refused by the validator (`required`) before the
            // permission pipeline could be observed, so a denied probe would answer 422 instead of the 403 it asserts.
            new JsonObject { ["ordered_ids"] = new JsonArray(ctx.NodeId.ToString()) },
            IfMatch: "\"order:sha256:" + new string('0', 64) + "\"", IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/authoring/nodes/{n}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/authoring/nodes/{ctx.NodeId}",
            IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/checklist-items", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/checklist-items"));
        Add("POST", "/v1/projects/{p}/authoring/checklist-items", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/checklist-items",
            new JsonObject { ["node_id"] = ctx.NodeId.ToString(), ["title"] = "probe item", ["priority"] = "medium" },
            IdempotencyKey: Key()));
        Add("PATCH", "/v1/projects/{p}/authoring/checklist-items/{i}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}/authoring/checklist-items/{ctx.ItemId}",
            new JsonObject { ["title"] = "probe item" }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/authoring/checklist-items/{i}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/authoring/checklist-items/{ctx.ItemId}",
            IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/manual-cases", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases"));
        Add("POST", "/v1/projects/{p}/authoring/manual-cases", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases",
            new JsonObject
            {
                ["checklist_item_id"] = ctx.ItemId.ToString(),
                ["title"] = "probe case",
                ["steps"] = new JsonArray(new JsonObject { ["no"] = 1, ["action"] = "open the page", ["expected"] = "it renders" }),
                ["priority"] = "medium",
            },
            IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/manual-cases/{m}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}"));
        Add("PATCH", "/v1/projects/{p}/authoring/manual-cases/{m}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}",
            new JsonObject { ["title"] = "probe case" }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/authoring/manual-cases/{m}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}",
            IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/state", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}/state",
            new JsonObject { ["state"] = "approved" }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/item", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}/item",
            new JsonObject { ["checklist_item_id"] = ctx.ItemId.ToString() }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/tracker-bugs", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/tracker-bugs"));
        Add("GET", "/v1/projects/{p}/tracker-item-links", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/tracker-item-links?manual_test_case_id={ctx.ManualCaseId}"));
        Add("POST", "/v1/projects/{p}/tracker-item-links", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker-item-links",
            new JsonObject { ["tracker_item_id"] = Guid.NewGuid().ToString(), ["manual_test_case_id"] = ctx.ManualCaseId.ToString() }, IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/tracker-item-links/{l}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/tracker-item-links/{Guid.NewGuid():D}",
            IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/case-import-mappings", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/case-import-mappings"));
        Add("POST", "/v1/projects/{p}/case-import-mappings", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/case-import-mappings",
            new JsonObject { ["producer_id"] = "junit", ["suite_key"] = "", ["name"] = "probe", ["case_id"] = ctx.CaseId.ToString() }, IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/case-registrations", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/case-registrations",
            new JsonObject
            {
                ["commit_sha"] = "aaaaaaa1111111",
                ["files"] = new JsonArray(new JsonObject { ["path"] = "tests/probe.spec.ts", ["content"] = "// evidgate.id: 018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f\ntest('x', () => {});" }),
            }));
        Add("POST", "/v1/case-import-mappings/{m}/resolve", _ => new(HttpMethod.Post, $"/v1/case-import-mappings/{Guid.CreateVersion7():D}/resolve",
            new JsonObject { ["action"] = "dismiss" }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/requirements", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/requirements"));
        Add("POST", "/v1/projects/{p}/authoring/requirements", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/requirements",
            new JsonObject { ["kind"] = "user_story", ["title"] = "probe requirement" }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/requirements/{r}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}"));
        Add("PATCH", "/v1/projects/{p}/authoring/requirements/{r}", ctx => new(HttpMethod.Patch, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}",
            new JsonObject { ["title"] = "probe requirement" }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/authoring/requirements/{r}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}",
            IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/requirements/{r}/versions", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/versions"));
        Add("POST", "/v1/projects/{p}/authoring/requirements/{r}/restore", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/restore",
            new JsonObject { ["version_id"] = ctx.AuthoringVersionId.ToString(), ["reason"] = "probe restore" }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/requirements/{r}/coverage", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/coverage"));
        Add("POST", "/v1/projects/{p}/authoring/requirements/{r}/links", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/links",
            new JsonObject { ["checklist_item_id"] = ctx.ItemId.ToString() }, IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/authoring/requirements/{r}/links/{l}", ctx => new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/links/{ctx.AuthoringVersionId}",
            IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/requirements/{r}/links/{l}/relink", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/links/{ctx.AuthoringVersionId}/relink",
            new JsonObject { ["pinned_version_id"] = ctx.AuthoringVersionId.ToString(), ["expected_version_id"] = ctx.AuthoringVersionId.ToString() }, IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/requirements/{r}/links/{l}/dismiss", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/requirements/{ctx.RequirementId}/links/{ctx.AuthoringVersionId}/dismiss",
            new JsonObject { ["pinned_version_id"] = ctx.AuthoringVersionId.ToString(), ["expected_version_id"] = ctx.AuthoringVersionId.ToString(), ["reason"] = "probe review" }, IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/generated-scripts/context", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/context",
            new JsonObject { ["manual_test_case_id"] = ctx.ManualCaseId.ToString(), ["environment_key"] = "staging" }));
        Add("POST", "/v1/projects/{p}/generated-scripts", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts",
            new JsonObject(), IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/generated-scripts", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/generated-scripts"));
        Add("GET", "/v1/projects/{p}/generated-scripts/{s}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}"));
        Add("GET", "/v1/projects/{p}/generated-scripts/{s}/content", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/content"));
        Add("GET", "/v1/projects/{p}/generated-scripts/{s}/revision", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/revision"));
        Add("POST", "/v1/projects/{p}/generated-scripts/{s}/approve", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/approve",
            new JsonObject { ["content_hash"] = "sha256:" + new string('a', 64) }, IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/generated-scripts/{s}/stability-check", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/stability-check",
            new JsonObject(), IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/generated-scripts/{s}/activate", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/activate",
            new JsonObject(), IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/generated-scripts/{s}/retire", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/retire",
            new JsonObject { ["reason"] = "withdrawn" }, IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/artifacts/upload-url",
            new JsonObject
            {
                ["kind"] = "a11y_snapshot",
                ["media_type"] = "application/json",
                ["bytes"] = 1024,
                ["sha256"] = "sha256:" + new string('b', 64),
                ["step_nos"] = new JsonArray { 1 },
            }, IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/artifacts/{Guid.CreateVersion7()}/complete",
            IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/generated-scripts/{s}/artifacts", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/generated-scripts/{ctx.AuthoringVersionId}/artifacts"));
        Add("GET", "/v1/projects/{p}/testability", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/testability"));
        Add("GET", "/v1/projects/{p}/authoring/reports", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/reports"));
        Add("POST", "/v1/projects/{p}/authoring/reports", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/reports",
            new JsonObject
            {
                ["scope_kind"] = "requirements",
                ["selected_ids"] = new JsonArray { ctx.RequirementId.ToString() },
                ["sections"] = new JsonArray { "test_plan" },
                ["language"] = "en",
            }, IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/reports/{r}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/reports/{ctx.AuthoringVersionId}"));
        Add("GET", "/v1/projects/{p}/authoring/reports/{r}/download", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/reports/{ctx.AuthoringVersionId}/download?format=xlsx"));
        Add("GET", "/v1/projects/{p}/authoring/reports/jobs/{j}", ctx => new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/reports/jobs/{ctx.AuthoringVersionId}"));
        Add("POST", "/v1/projects/{p}/authoring/reports/{r}/shares", ctx => new(HttpMethod.Post,
            $"/v1/projects/{ctx.ProjectId}/authoring/reports/{ctx.AuthoringVersionId}/shares",
            new JsonObject { ["expires_in_days"] = 30 }));
        Add("GET", "/v1/projects/{p}/authoring/reports/{r}/shares", ctx => new(HttpMethod.Get,
            $"/v1/projects/{ctx.ProjectId}/authoring/reports/{ctx.AuthoringVersionId}/shares"));
        Add("DELETE", "/v1/projects/{p}/authoring/reports/{r}/shares/{s}", ctx => new(HttpMethod.Delete,
            $"/v1/projects/{ctx.ProjectId}/authoring/reports/{ctx.AuthoringVersionId}/shares/{Guid.CreateVersion7()}"));
        Add("GET", "/v1/shared-report", _ => new(HttpMethod.Get, "/v1/shared-report"));
        Add("POST", "/v1/webhooks/email-provider", _ => new(HttpMethod.Post, "/v1/webhooks/email-provider"));
        // 13.1.1-T3: the version timeline (routes 22, 23) and the four restore routes (6, 11, 18, 24). The version id is
        // fresh, so a granted call answers 404 like the entity ids above; the restore routes carry If-Match exactly as
        // the spec declares them — routes 6/11/18 a row tag, route 24 none.
        Add("GET", "/v1/projects/{p}/authoring/versions", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/versions"));
        Add("GET", "/v1/projects/{p}/authoring/versions/{v}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/versions/{ctx.AuthoringVersionId}"));

        // 13.2.1-T1: the project AI-settings edge. No project has a saved version in this host, so the head answers the
        // platform default and the history answers an empty page; the save probe is a well-formed first save (If-Match
        // "0" tags that default), which the permission and XSRF stages refuse for this caller before any write.
        Add("GET", "/v1/projects/{p}/ai-settings", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/ai-settings"));
        Add("PUT", "/v1/projects/{p}/ai-settings", ctx => new(HttpMethod.Put, $"/v1/projects/{ctx.ProjectId}/ai-settings",
            new JsonObject
            {
                ["settings"] = new JsonObject
                {
                    ["description"] = string.Empty,
                    ["environment_url"] = null,
                    ["languages"] = new JsonArray("en", "vi"),
                    ["writing_style"] = string.Empty,
                    ["coverage_strategy"] = string.Empty,
                    ["priority_criteria"] = new JsonObject
                    {
                        ["critical"] = string.Empty,
                        ["high"] = string.Empty,
                        ["medium"] = string.Empty,
                        ["low"] = string.Empty,
                    },
                    ["exclusion_rules"] = string.Empty,
                    ["step_detail"] = string.Empty,
                },
                ["template"] = null,
                ["reason"] = null,
            },
            IfMatch: "\"0\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/ai-settings/versions", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/ai-settings/versions"));
        Add("GET", "/v1/projects/{p}/ai-settings/versions/{version_no}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/ai-settings/versions/1"));
        Add("GET", "/v1/projects/{p}/ai-settings/templates", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/ai-settings/templates"));
        // Role profile edge. No project has a custom profile in this host, so the lists answer empty pages
        // and the template catalogue is empty; the detail and version reads name a fresh id (404), and the save/update
        // probes are well-formed, which the permission and XSRF stages refuse for this caller before any write.
        Add("GET", "/v1/projects/{p}/role-profiles", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/role-profiles"));
        Add("POST", "/v1/projects/{p}/role-profiles", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/role-profiles",
                RoleProfileContentBody(), IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/role-profiles/{id}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/role-profiles/{Guid.CreateVersion7()}"));
        Add("PUT", "/v1/projects/{p}/role-profiles/{id}", ctx =>
            new(HttpMethod.Put, $"/v1/projects/{ctx.ProjectId}/role-profiles/{Guid.CreateVersion7()}",
                RoleProfileSaveBody(), IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/role-profiles/{id}/versions", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/role-profiles/{Guid.CreateVersion7()}/versions"));
        Add("GET", "/v1/role-prompt-templates", _ =>
            new(HttpMethod.Get, "/v1/role-prompt-templates"));
        Add("POST", "/v1/projects/{p}/authoring/nodes/{n}/restore", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/nodes/{ctx.NodeId}/restore",
                IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/checklist-items/{i}/restore", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/checklist-items/{ctx.ItemId}/restore",
                IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/restore", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}/restore",
                IfMatch: "\"1\"", IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/versions/{v}/restore", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/versions/{ctx.AuthoringVersionId}/restore",
                IdempotencyKey: Key()));

        // 13.1.1-T4: routes 20 and 21, the manual-case link pair. The catalog case id is a fresh id, so a granted link
        // answers 422 `case_not_found` (not 403) and a granted unlink 404 — exactly like the entity ids above.
        Add("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/links", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}/links",
                new JsonObject { ["test_case_id"] = Guid.NewGuid().ToString("D") }, IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/authoring/manual-cases/{m}/links/{c}", ctx =>
            new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/authoring/manual-cases/{ctx.ManualCaseId}/links/{Guid.NewGuid():D}",
                IdempotencyKey: Key()));

        // The pending-changes queue: every probe is a well-formed request, because the delegates read the body and
        // `If-Match` before the permission stage — a malformed one would answer 422 and the denied case could not see
        // the 403 it asserts. The change ids are fresh, so a granted call answers 404 like the entity ids above.
        Add("GET", "/v1/projects/{p}/authoring/changes", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/changes"));
        Add("POST", "/v1/projects/{p}/authoring/changes", ctx => new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/changes",
            new JsonObject
            {
                ["target_kind"] = "checklist_item",
                ["target_id"] = ctx.ItemId.ToString(),
                ["change_type"] = "comment",
                ["payload"] = new JsonObject { ["body"] = "probe comment" },
            },
            IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/changes/{c}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/changes/{Guid.NewGuid():D}"));
        Add("POST", "/v1/projects/{p}/authoring/changes/{c}/discard", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/changes/{Guid.NewGuid():D}/discard",
                IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/changes:apply", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/changes:apply",
                new JsonObject { ["change_ids"] = new JsonArray(Guid.NewGuid().ToString("D")) },
                IfMatch: "\"order:" + new string('0', 64) + "\"", IdempotencyKey: Key()));

        // The intake pair: a probe that carries a well-formed text body, so a denied caller is refused by the permission
        // stage rather than by request validation, and a granted one only records an intake of the project.
        Add("POST", "/v1/projects/{p}/authoring/intakes", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/intakes",
                new JsonObject { ["kind"] = "text", ["feature_node_id"] = ctx.NodeId.ToString(), ["text"] = "probe requirement" },
                IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/intakes/{i}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/intakes/{Guid.NewGuid():D}"));
        // The requirement-attachment routes: the policy read answers the kind limits, the upload-url probe carries a
        // well-formed body so a denied caller is refused by the permission stage, and the id routes address a fresh
        // id, so a granted caller answers its one 404 `artifact_not_found` and records nothing.
        Add("GET", "/v1/projects/{p}/authoring/inputs/upload-policy", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/inputs/upload-policy"));
        Add("POST", "/v1/projects/{p}/authoring/inputs/upload-url", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/inputs/upload-url",
                new JsonObject
                {
                    ["kind"] = "requirement_document",
                    ["media_type"] = "application/pdf",
                    ["bytes"] = 1024,
                    ["sha256"] = "sha256:" + new string('b', 64),
                    ["file_name"] = "probe.pdf",
                },
                IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/inputs/{a}/complete", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/inputs/{Guid.CreateVersion7():D}/complete",
                IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/inputs/{a}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/inputs/{Guid.CreateVersion7():D}"));
        Add("POST", "/v1/projects/{p}/authoring/intakes/{i}/spec-section", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/intakes/{Guid.NewGuid():D}/spec-section",
                new JsonObject { ["title"] = "probe section" },
                IdempotencyKey: Key()));
        // The generation routes: well-formed bodies so a denied caller is refused by the permission stage; a granted
        // caller answers the preflight refusal or a 404 without creating a row this scan would read back.
        Add("POST", "/v1/projects/{p}/authoring/generations", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/generations",
                new JsonObject
                {
                    ["action"] = "checklist",
                    ["intake_id"] = Guid.NewGuid().ToString("D"),
                    ["role_profile_ref"] = new JsonObject
                    {
                        ["profile_id"] = Guid.NewGuid().ToString("D"),
                        ["version_no"] = 1,
                        ["source"] = "custom",
                    },
                },
                IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/generations/estimate", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/generations/estimate",
                new JsonObject
                {
                    ["action"] = "test_case",
                    ["checklist_item_ids"] = new JsonArray { Guid.CreateVersion7().ToString("D") },
                    ["role_profile_ref"] = new JsonObject
                    {
                        ["profile_id"] = Guid.NewGuid().ToString("D"),
                        ["version_no"] = 1,
                        ["source"] = "custom",
                    },
                }));
        Add("GET", "/v1/projects/{p}/authoring/generations", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/generations"));
        Add("GET", "/v1/projects/{p}/authoring/generations/{g}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/generations/{Guid.NewGuid():D}"));
        Add("POST", "/v1/projects/{p}/authoring/generations/{g}/cancel", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/generations/{Guid.NewGuid():D}/cancel",
                new JsonObject(), IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/authoring/generations/{g}/accept", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/generations/{Guid.NewGuid():D}/accept",
                new JsonObject { ["refs"] = new JsonArray { new JsonObject { ["entity_kind"] = "checklist_item", ["entity_id"] = Guid.CreateVersion7().ToString("D"), ["version_no"] = 1 } } },
                IfMatch: "\"1\"", IdempotencyKey: Key()));

        // 13.10.2: the manual run routes. The probes carry well-formed bodies and keys so a denied caller is refused by
        // the permission stage; run, run-case and release ids are fresh, so a granted caller answers 404/422 and
        // nothing is created. The list route answers an empty page and the detail a 404, both without a secret.
        Add("POST", "/v1/projects/{p}/manual-runs", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/manual-runs",
                new JsonObject
                {
                    ["name"] = "Probe manual run",
                    ["build_label"] = "probe-build",
                    ["selection"] = new JsonObject { ["case_ids"] = new JsonArray { ctx.ManualCaseId.ToString("D") } },
                },
                IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/manual-runs", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/manual-runs"));
        Add("GET", "/v1/manual-runs/{r}", _ =>
            new(HttpMethod.Get, $"/v1/manual-runs/{Guid.CreateVersion7()}"));
        Add("POST", "/v1/manual-runs/{r}/results", _ =>
            new(HttpMethod.Post, $"/v1/manual-runs/{Guid.CreateVersion7()}/results",
                new JsonObject
                {
                    ["run_case_id"] = Guid.CreateVersion7().ToString(),
                    ["status"] = "passed",
                },
                IdempotencyKey: Key()));
        Add("POST", "/v1/manual-runs/{r}/release", _ =>
            new(HttpMethod.Post, $"/v1/manual-runs/{Guid.CreateVersion7()}/release",
                new JsonObject { ["release_id"] = Guid.CreateVersion7().ToString() },
                IdempotencyKey: Key()));
        Add("POST", "/v1/manual-runs/{r}/close", _ =>
            new(HttpMethod.Post, $"/v1/manual-runs/{Guid.CreateVersion7()}/close", IdempotencyKey: Key()));
        Add("POST", "/v1/manual-runs/{r}/cases/{c}/files/upload-url", _ =>
            new(HttpMethod.Post, $"/v1/manual-runs/{Guid.CreateVersion7()}/cases/{Guid.CreateVersion7()}/files/upload-url",
                new JsonObject
                {
                    ["kind"] = "screenshot",
                    ["media_type"] = "image/png",
                    ["bytes"] = 1024,
                    ["sha256"] = "sha256:" + new string('b', 64),
                    ["file_name"] = "probe.png",
                },
                IdempotencyKey: Key()));
        Add("POST", "/v1/manual-runs/{r}/cases/{c}/files/{a}/complete", _ =>
            new(HttpMethod.Post, $"/v1/manual-runs/{Guid.CreateVersion7()}/cases/{Guid.CreateVersion7()}/files/{Guid.CreateVersion7()}/complete",
                IdempotencyKey: Key()));
        Add("GET", "/v1/manual-runs/{r}/summary", _ =>
            new(HttpMethod.Get, $"/v1/manual-runs/{Guid.CreateVersion7()}/summary"));

        // The tracker connection routes.
        Add("POST", "/v1/projects/{p}/tracker-connections/{provider}/authorize", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker-connections/linear/authorize"));
        // The probe's state names no consent and no org. This harness publishes the tenant itself, so a denied caller
        // reaches authorization and answers 403. In production a state naming no org leaves no tenant, and the tenant
        // requirement answers 401 before authorization (TrackerCallbackEndpointTests).
        Add("GET", "/v1/tracker-connections/{provider}/callback", _ =>
            new(HttpMethod.Get, "/v1/tracker-connections/linear/callback?code=probe&state=probe"));
        Add("GET", "/v1/projects/{p}/tracker-connections", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/tracker-connections"));
        Add("DELETE", "/v1/projects/{p}/tracker-connections/{c}", ctx =>
            new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}",
                IdempotencyKey: Key()));

        // Write consent and filing. Ids are random, so a granted caller answers 404 and a denied one 403.
        Add("POST", "/v1/projects/{p}/tracker-connections/{c}/write-consent", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/write-consent",
                IdempotencyKey: Key()));
        Add("DELETE", "/v1/projects/{p}/tracker-connections/{c}/write-consent", ctx =>
            new(HttpMethod.Delete, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/write-consent",
                IdempotencyKey: Key()));
        Add("POST", "/v1/projects/{p}/tracker/issues/preview", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker/issues/preview",
                TrackerFiling(contentHash: null)));
        Add("POST", "/v1/projects/{p}/tracker/issues", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker/issues",
                TrackerFiling(contentHash: new string('a', 64)), IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/tracker/issues/{operationId}", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/tracker/issues/{Guid.NewGuid():D}"));

        // The tracker import routes. The connection is a random id, so a granted caller answers 404 and a denied one
        // 403; the bodies are valid so a denied probe is refused by the permission stage, not by validation.
        Add("GET", "/v1/projects/{p}/tracker-connections/{c}/resources", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/resources"));
        Add("POST", "/v1/projects/{p}/tracker-connections/{c}/import-preview", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/import-preview",
                new JsonObject { ["resource_id"] = "probe" }));
        Add("POST", "/v1/projects/{p}/tracker-connections/{c}/import", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/import",
                new JsonObject { ["resource_id"] = "probe" }));

        // The tracker sync pair. The connection is a random id, so a granted caller answers 404 and a denied one 403.
        Add("POST", "/v1/projects/{p}/tracker-connections/{c}/sync", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/sync",
                IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/tracker-connections/{c}/sync", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/tracker-connections/{Guid.NewGuid():D}/sync"));

        // 13.1.1-T5: route 25, the import/export pair. The import probe is a dry run of a valid one-row JSON document —
        // a body the readers refuse would answer 422 before the permission stage, so a denied probe could not observe
        // the 403 it asserts — and a dry run writes nothing even for a granted caller.
        Add("POST", "/v1/projects/{p}/authoring/import", ctx =>
            new(HttpMethod.Post, $"/v1/projects/{ctx.ProjectId}/authoring/import?format=json&dry_run=true",
                new JsonObject
                {
                    ["format"] = "authoring-import",
                    ["version"] = 1,
                    ["rows"] = new JsonArray(new JsonObject
                    {
                        ["kind"] = "node",
                        ["key"] = "n1",
                        ["node_kind"] = "module",
                        ["title"] = "probe module",
                    }),
                },
                IdempotencyKey: Key()));
        Add("GET", "/v1/projects/{p}/authoring/export", ctx =>
            new(HttpMethod.Get, $"/v1/projects/{ctx.ProjectId}/authoring/export?format=csv"));

        return builders;
    }

    private static string Key() => Guid.NewGuid().ToString("N");

    private static JsonObject TrackerFiling(string? contentHash)
    {
        var body = new JsonObject
        {
            ["connection_id"] = Guid.NewGuid().ToString(),
            ["source"] = new JsonObject { ["manual_result_id"] = Guid.NewGuid().ToString() },
        };
        if (contentHash is not null)
        {
            body["content_hash"] = contentHash;
        }

        return body;
    }

    /// <summary>A role profile document inside every contract bound, for the create and update probes.</summary>
    private static JsonObject RoleProfileContent() => new()
    {
        ["name"] = "Probe profile",
        ["description"] = string.Empty,
        ["language"] = "en",
        ["style_instructions"] = string.Empty,
        ["allowed_output_kinds"] = new JsonArray("checklist"),
    };

    /// <summary>The create body: the document alone, no clone.</summary>
    private static JsonObject RoleProfileContentBody() => new()
    {
        ["content"] = RoleProfileContent(),
        ["reason"] = null,
    };

    /// <summary>The update body: the document and the `retired` flag every save carries.</summary>
    private static JsonObject RoleProfileSaveBody() => new()
    {
        ["content"] = RoleProfileContent(),
        ["retired"] = false,
        ["reason"] = null,
    };

    /// <summary>The draft body the create route accepts (03.6.1): one file inside every content bound.</summary>
    private static JsonObject DraftBody() => new()
    {
        ["kind"] = "template",
        ["base_commit"] = "abcdef1",
        ["content"] = new JsonObject
        {
            ["files"] = new JsonArray
            {
                new JsonObject
                {
                    ["path"] = "tests/probe.ts",
                    ["body_sha"] = "sha256:" + new string('a', 64),
                    ["body_ref"] = "drafts/probe.ts",
                },
            },
        },
    };

    private static JsonObject DraftUpdateBody() => new()
    {
        ["content"] = new JsonObject
        {
            ["files"] = new JsonArray
            {
                new JsonObject
                {
                    ["path"] = "tests/probe-updated.ts",
                    ["body_sha"] = "sha256:" + new string('a', 64),
                    ["body_ref"] = "drafts/probe-updated.ts",
                },
            },
        },
    };

    private static JsonObject Environment() => new()
    {
        ["base_urls"] = new JsonObject { ["web"] = "https://probe.example.test" },
        ["dependency_versions"] = new JsonObject { ["postgres"] = "18.0" },
    };

    private static JsonObject Waiver(RouteRequestContext ctx) => new()
    {
        ["project_id"] = ctx.ProjectId.ToString(),
        ["scope"] = "case",
        ["target_id"] = ctx.CaseId.ToString(),
        ["reason"] = "probe",
        ["expires_at"] = DateTimeOffset.UtcNow.AddDays(30).ToString("O", CultureInfo.InvariantCulture),
    };

    private static JsonObject Quarantine(RouteRequestContext ctx) => new()
    {
        ["project_id"] = ctx.ProjectId.ToString(),
        ["case_id"] = ctx.CaseId.ToString(),
        ["owner"] = ctx.MembershipId.ToString(),
        ["reason"] = "probe",
        ["expires_at"] = DateTimeOffset.UtcNow.AddDays(30).ToString("O", CultureInfo.InvariantCulture),
    };

    private static JsonObject Run(RouteRequestContext ctx) => new()
    {
        ["manifest_id"] = ctx.ManifestId.ToString(),
    };

    /// <summary>
    /// The <c>POST /v1/projects/{p}/releases</c> body: a name, the default `draft` state and one
    /// component whose digest is a well-formed `sha256:` value and whose environment revision is the seeded one, so
    /// a granted caller reaches the command instead of a 400 or a 422.
    /// </summary>
    private static JsonObject ReleaseCreate(RouteRequestContext ctx) => new()
    {
        ["name"] = "probe release " + Guid.CreateVersion7().ToString("N"),
        ["components"] = new JsonArray(new JsonObject
        {
            ["component_key"] = "web",
            ["digest"] = "sha256:" + new string('a', 64),
            ["environment_revision_id"] = ctx.EnvironmentRevisionId.ToString(),
        }),
    };

    /// <summary>
    /// The <c>POST /v1/artifacts/upload-url</c> body (06.1.2 §5): the run is addressed in the body, not the path,
    /// so a fresh id is used - the route answers 404 <c>not_found</c> for an unknown run, which is what the
    /// ci-producer and isolation matrices expect (never a 403). The rest is a shape-valid body.
    /// </summary>
    private static JsonObject UploadUrl() => new()
    {
        ["run_id"] = Guid.CreateVersion7().ToString(),
        ["producer_id"] = "probe-producer",
        ["execution_key"] = new string('a', 64),
        ["attempt_no"] = 1,
        ["kind"] = "trace",
        ["media_type"] = "application/json",
        ["bytes"] = 1024,
        ["sha256"] = "sha256:" + new string('b', 64),
    };

    private static JsonObject Manifest(RouteRequestContext ctx) => new()
    {
        ["schema_version"] = 1,
        ["suite_revision_id"] = ctx.SuiteRevisionId.ToString(),
        ["environment_revision_id"] = ctx.EnvironmentRevisionId.ToString(),
        ["planned_executions"] = new JsonArray(new JsonObject
        {
            ["case_revision_id"] = ctx.CaseRevisionId.ToString(),
            ["variant"] = new JsonObject { ["params"] = new JsonObject { ["browser"] = "chromium" } },
            ["target_env"] = "staging",
        }),
        ["matrix"] = new JsonObject
        {
            ["case_revision_ids"] = new JsonArray(ctx.CaseRevisionId.ToString()),
            ["variants"] = new JsonArray(new JsonObject { ["params"] = new JsonObject { ["browser"] = "chromium" } }),
            ["target_envs"] = new JsonArray("staging"),
        },
        ["shard_plan"] = new JsonObject
        {
            ["shards"] = new JsonArray(new JsonObject { ["shard_id"] = "s0", ["from_index"] = 0, ["to_index"] = 1 }),
        },
        ["env_needs"] = new JsonObject
        {
            ["target_envs"] = new JsonArray(new JsonObject { ["target_env"] = "staging" }),
        },
    };
}

/// <summary>
/// Sends a <see cref="RouteRequest"/> through a real host and judges the answer against the
/// 00 §9.2 denial envelope (02.2.1-T3): every violation is one line naming the route, the
/// status and the <c>error.code</c>, so one run lists every route that answered wrongly.
/// </summary>
internal static class RouteProbe
{
    /// <summary>Sends the request; the caller owns the response.</summary>
    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        RouteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);

        using var message = new HttpRequestMessage(request.Method, request.Url);
        if (request.Body is not null)
        {
            message.Content = new StringContent(request.Body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        if (request.IfMatch is not null)
        {
            message.Headers.TryAddWithoutValidation("If-Match", request.IfMatch);
        }

        if (request.IdempotencyKey is not null)
        {
            message.Headers.TryAddWithoutValidation("Idempotency-Key", request.IdempotencyKey);
        }

        if (request.Bearer is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.Bearer);
        }

        if (request.Claims is { } claims)
        {
            message.Headers.TryAddWithoutValidation(ServicePrincipalProbeFactory.ClaimsHeader, string.Join(",", claims));
        }

        return await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Null when the answer is the 403 <c>forbidden</c> envelope, else the violation line.</summary>
    internal static Task<string?> ForbiddenViolationAsync(
        ServedRoute route,
        HttpResponseMessage response,
        CancellationToken cancellationToken) =>
        DeniedViolationAsync(route, response, ApiErrorCode.Forbidden, cancellationToken);

    /// <summary>Null when the answer is the 403 envelope with <paramref name="expectedCode"/>, else the violation line.</summary>
    internal static async Task<string?> DeniedViolationAsync(
        ServedRoute route,
        HttpResponseMessage response,
        string expectedCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(response);

        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return $"{route.Method} {route.Template}: expected 403, got {(int)response.StatusCode}";
        }

        if (!response.Headers.Contains("X-Request-Id"))
        {
            return $"{route.Method} {route.Template}: 403 without X-Request-Id";
        }

        using var envelope = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var error = envelope.RootElement.GetProperty("error");
        var code = error.GetProperty("code").GetString();
        if (!string.Equals(code, expectedCode, StringComparison.Ordinal))
        {
            return $"{route.Method} {route.Template}: 403 with error.code '{code}' (expected '{expectedCode}')";
        }

        if (error.GetProperty("retryable").GetBoolean())
        {
            return $"{route.Method} {route.Template}: 403 retryable true";
        }

        return null;
    }

    /// <summary>Null when the answer is NOT the 403 <c>forbidden</c> envelope, else the violation line.</summary>
    internal static async Task<string?> NotForbiddenViolationAsync(
        ServedRoute route,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(response);

        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return null;
        }

        var code = await CodeAsync(response, cancellationToken).ConfigureAwait(false);
        return string.Equals(code, ApiErrorCode.Forbidden, StringComparison.Ordinal)
            ? $"{route.Method} {route.Template}: expected not-403, got 403 forbidden"
            : null;
    }

    /// <summary>The <c>error.code</c> of an envelope body, or null when the body is not one.</summary>
    internal static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        using var envelope = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return envelope.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;
    }
}

/// <summary>
/// A cheap fingerprint of everything an org owns, read through the harness's owner
/// connection: the org's own <c>organization</c> row plus every <c>public</c> table with an
/// <c>org_id</c> column (discovered from <c>information_schema</c>, partitions folded into
/// their parent) summed into one count. Equal before and after a block of requests means
/// none of them wrote to the org (02.2.1-T3, AC3/AC4 — the "nothing was written" half of a
/// denial).
/// </summary>
internal static class OrgRowCounter
{
    /// <summary>The total row count of <paramref name="orgId"/>'s tables, as the owner.</summary>
    internal static async Task<long> CountAsync(
        DatabaseFixture fixture,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var tables = new List<string>();
        await using (var discover = new NpgsqlCommand(
            """
            select c.table_name::text
              from information_schema.columns c
              join information_schema.tables t
                on t.table_schema = c.table_schema and t.table_name = c.table_name and t.table_type = 'BASE TABLE'
              join pg_catalog.pg_class pc
                on pc.oid = format('%I.%I', c.table_schema, c.table_name)::regclass
             where c.table_schema = 'public'
               and c.column_name = 'org_id'
               and not pc.relispartition
             order by c.table_name
            """,
            connection))
        {
            await using var reader = await discover.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var selects = new List<string> { "select count(*) from public.organization where id = @org" };
        foreach (var table in tables)
        {
            var quoted = "\"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            selects.Add($"select count(*) from public.{quoted} where org_id = @org");
        }

        await using var command = new NpgsqlCommand(
            "select " + string.Join(" + ", selects.Select(select => $"({select})")),
            connection);
        command.Parameters.AddWithValue("org", orgId);

        var total = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(total, CultureInfo.InvariantCulture);
    }
}
