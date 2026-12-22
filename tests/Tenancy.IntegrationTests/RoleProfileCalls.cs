using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The HTTP edge and the row reads the role-profile suites share: one request builder that spells out the two
/// preconditions a save carries (<c>If-Match</c>, <c>Idempotency-Key</c>), the five-member document the canonical hash
/// is computed over, and the reads the version, audit and quota assertions depend on.
/// </summary>
/// <remarks>
/// The suites talk to the routes and read rows; they use no module type as a seam, so a diverging implementation fails
/// a test instead of being dodged by the caller. Stored documents are read from the row's own columns, which is what
/// makes "the hash covers what the database holds" a real check rather than a restatement of the response.
/// </remarks>
internal static class RoleProfileCalls
{
    /// <summary>The audited action of a create.</summary>
    internal const string AuditCreate = "authoring.role_profile.create";

    /// <summary>The audited action of a real change to an existing profile.</summary>
    internal const string AuditUpdate = "authoring.role_profile.update";

    internal const int NameLimit = 80;

    internal const int DescriptionLimit = 300;

    internal const int InstructionsLimit = 1500;

    internal const int ReasonLimit = 500;

    /// <summary>Custom profiles one project may hold, retired included.</summary>
    internal const int ProjectCap = 20;

    /// <summary>The configuration key of the per-organization ceiling.</summary>
    internal const string TenantCeilingKey = "EVIDGATE:Tenancy:RoleProfiles:MaxPerOrganization";

    /// <summary>One project of one org, its founder and the client the routes are called on.</summary>
    internal sealed record World(
        TenancyApiFactory Api,
        HttpClient Client,
        string Database,
        Guid User,
        Guid Org,
        Guid Project) : IAsyncDisposable
    {
        /// <summary>The founder's headers: the <c>tenant_admin</c> that may write.</summary>
        public Action<HttpRequestHeaders> As => CallerFor(User);

        /// <summary>The headers of one member of the org.</summary>
        public Action<HttpRequestHeaders> CallerFor(Guid user) => TenancyApiFactory.Resolved(user: user, orgHeader: Org);

        /// <summary><c>/v1/projects/{p}/role-profiles</c>.</summary>
        public string Profiles => $"/v1/projects/{Project}/role-profiles";

        /// <summary>One profile's route.</summary>
        /// <param name="id">The profile id.</param>
        public string ProfileUrl(Guid id) => $"{Profiles}/{id}";

        /// <summary>One profile's history route.</summary>
        /// <param name="id">The profile id.</param>
        public string VersionsUrl(Guid id) => $"{ProfileUrl(id)}/versions";

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    /// <summary>One stored version, read from the row's columns rather than from the response.</summary>
    internal sealed record StoredVersion(JsonObject Content, bool Retired, string ContentHash, Guid AuthorMembershipId, string? Reason);

    /// <summary>A fresh org with one project, as its founder.</summary>
    /// <param name="fixture">The harness fixture.</param>
    /// <param name="hosts">A pooled host source; null builds a private host.</param>
    /// <param name="database">The database; null is the run's shared one.</param>
    /// <param name="configuration">Host configuration; makes the host private.</param>
    internal static async Task<World> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool? hosts = null,
        string? database = null,
        IReadOnlyDictionary<string, string?>? configuration = null)
    {
        database ??= await fixture.SharedDatabaseAsync();
        var api = hosts?.RealResolver(database, configuration)
            ?? TenancyApiFactory.RealResolver(fixture.AppConnectionString(database), configuration);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await RegistryApi.CreateOrgAsync(client, user, Unique.Slug("acme"));
        var project = await RegistryApi.CreateProjectAsync(client, user, org, Unique.Slug("checkout"));

        return new World(api, client, database, user, org, project);
    }

    /// <summary>A world whose org may hold only <paramref name="ceiling"/> custom profiles in total.</summary>
    /// <param name="fixture">The harness fixture.</param>
    /// <param name="ceiling">The tenant ceiling.</param>
    internal static Task<World> StartWithCeilingAsync(PostgresTenancyFixture fixture, int ceiling) =>
        StartAsync(
            fixture,
            configuration: new Dictionary<string, string?>
            {
                [TenantCeilingKey] = ceiling.ToString(CultureInfo.InvariantCulture),
            });

    /// <summary>A second project in the world's org (a sibling).</summary>
    /// <param name="world">The world.</param>
    internal static Task<Guid> SiblingProjectAsync(World world) =>
        RegistryApi.CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("sibling"));

    /// <summary>The canonical document: all five members, kinds sorted ordinal.</summary>
    /// <param name="name">The name.</param>
    /// <param name="description">The description.</param>
    /// <param name="instructions">The style instructions.</param>
    /// <param name="language">The language.</param>
    internal static JsonObject Document(
        string name = "Release reviewer",
        string description = "Reviews release checklists",
        string instructions = "Be concise and cite the requirement.",
        string language = "en") => new()
        {
            ["name"] = name,
            ["description"] = description,
            ["language"] = language,
            ["style_instructions"] = instructions,
            ["allowed_output_kinds"] = new JsonArray("checklist", "test_case"),
        };

    /// <summary>The create body for a from-scratch profile.</summary>
    /// <param name="content">The document.</param>
    /// <param name="reason">The reason, or null.</param>
    internal static JsonObject CreateBody(JsonObject content, string? reason = null)
    {
        var body = new JsonObject { ["content"] = content.DeepClone() };
        if (reason is not null)
        {
            body["reason"] = reason;
        }

        return body;
    }

    /// <summary>The create body for a clone of a platform template.</summary>
    /// <param name="template">The template id.</param>
    /// <param name="seedVersion">The template version.</param>
    internal static JsonObject CloneBody(Guid template, int seedVersion = 1) => new()
    {
        ["clone_seed"] = new JsonObject { ["id"] = template, ["seed_version"] = seedVersion },
    };

    /// <summary>The save body.</summary>
    /// <param name="content">The document.</param>
    /// <param name="retired">The retired flag.</param>
    /// <param name="reason">The reason, or null.</param>
    internal static JsonObject SaveBody(JsonObject content, bool retired = false, string? reason = null)
    {
        var body = new JsonObject { ["content"] = content.DeepClone(), ["retired"] = retired };
        if (reason is not null)
        {
            body["reason"] = reason;
        }

        return body;
    }

    /// <summary>The canonical hash of one effective state: RFC 8785 over <c>{content, retired}</c>.</summary>
    /// <param name="content">The document.</param>
    /// <param name="retired">The retired flag.</param>
    internal static string HashOf(JsonNode content, bool retired = false) =>
        CanonicalHash.Compute(new JsonObject { ["content"] = content.DeepClone(), ["retired"] = retired }.ToJsonString());

    /// <summary>One request with the caller's headers and the two preconditions, when the case needs them.</summary>
    internal static async Task<ApiAnswer> SendAsync(
        HttpClient client,
        Action<HttpRequestHeaders> caller,
        HttpMethod method,
        string url,
        string? json = null,
        string? ifMatch = null,
        string? idempotencyKey = null,
        bool withIdempotencyKey = true)
    {
        using var request = new HttpRequestMessage(method, url);
        caller(request.Headers);

        if (withIdempotencyKey && method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey ?? RegistryApi.NewKey());
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(string.IsNullOrEmpty(text) ? "{}" : text);

        return new ApiAnswer(response.StatusCode, document.RootElement.Clone(), response.Headers);
    }

    /// <summary><c>POST /role-profiles</c>.</summary>
    internal static Task<ApiAnswer> CreateAsync(
        World world,
        JsonNode body,
        string? idempotencyKey = null,
        Action<HttpRequestHeaders>? caller = null,
        bool withIdempotencyKey = true) =>
        SendAsync(world.Client, caller ?? world.As, HttpMethod.Post, world.Profiles, body.ToJsonString(), null, idempotencyKey, withIdempotencyKey);

    /// <summary>Creates a profile and asserts the 201; returns its id.</summary>
    /// <param name="world">The world.</param>
    /// <param name="content">The document; a default one when null.</param>
    internal static async Task<Guid> CreatedAsync(World world, JsonObject? content = null)
    {
        var created = await CreateAsync(world, CreateBody(content ?? Document()));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        return created.Id();
    }

    /// <summary><c>PUT /role-profiles/{id}</c>.</summary>
    internal static Task<ApiAnswer> SaveAsync(
        World world,
        Guid id,
        JsonNode body,
        string? ifMatch,
        string? idempotencyKey = null,
        Action<HttpRequestHeaders>? caller = null,
        bool withIdempotencyKey = true) =>
        SendAsync(world.Client, caller ?? world.As, HttpMethod.Put, world.ProfileUrl(id), body.ToJsonString(), ifMatch, idempotencyKey, withIdempotencyKey);

    /// <summary><c>GET</c> one route with the caller's headers.</summary>
    internal static Task<ApiAnswer> GetAsync(World world, string url, Action<HttpRequestHeaders>? caller = null) =>
        SendAsync(world.Client, caller ?? world.As, HttpMethod.Get, url);

    /// <summary>The tag a version number is sent as.</summary>
    /// <param name="version">The version number.</param>
    internal static string Tag(int version) => $"\"{version}\"";

    /// <summary>Starts every call before awaiting any, so the requests race on the server, and returns their answers.</summary>
    /// <param name="calls">The calls.</param>
    internal static Task<ApiAnswer[]> RaceAsync(params Func<Task<ApiAnswer>>[] calls)
    {
        var running = new Task<ApiAnswer>[calls.Length];
        for (var index = 0; index < calls.Length; index++)
        {
            running[index] = calls[index]();
        }

        return Task.WhenAll(running);
    }

    /// <summary>The <c>details[]</c> of an error envelope as (path, reason) pairs.</summary>
    internal static IReadOnlyList<(string? Path, string Reason)> Details(ApiAnswer answer) =>
    [
        .. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Select(detail => (detail.GetProperty("path").GetString(), detail.GetProperty("reason").GetString()!)),
    ];

    /// <summary>Asserts a 422 whose details blame exactly <paramref name="path"/> with <paramref name="reason"/>.</summary>
    internal static void ShouldRefuse(ApiAnswer answer, string path, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");

        var blamed = Details(answer).Where(detail => detail.Path == path).ToList();

        blamed.Count.ShouldBe(1, $"exactly one detail must blame '{path}': {string.Join(", ", Details(answer).Select(d => d.Path))}");
        blamed[0].Reason.ShouldBe(reason);
    }

    /// <summary>The body's items, as JSON objects.</summary>
    internal static IReadOnlyList<JsonElement> Items(ApiAnswer answer) => [.. answer.Body.GetProperty("items").EnumerateArray()];

    /// <summary>The next-page cursor, or null on the last page.</summary>
    internal static string? NextCursor(ApiAnswer answer) =>
        answer.Body.TryGetProperty("next_cursor", out var cursor) && cursor.ValueKind == JsonValueKind.String ? cursor.GetString() : null;

    /// <summary>The org's custom profile identities.</summary>
    internal static Task<long> IdentityCountAsync(PostgresTenancyFixture fixture, World world) =>
        fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.role_profile where org_id = '{world.Org}'");

    /// <summary>The org's profile versions, optionally of one profile.</summary>
    internal static Task<long> VersionCountAsync(PostgresTenancyFixture fixture, World world, Guid? profile = null) =>
        fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.role_profile_version where org_id = '{world.Org}'"
            + (profile is { } id ? $" and profile_id = '{id}'" : string.Empty));

    /// <summary>The org's audit rows of the profile actions.</summary>
    internal static Task<long> AuditCountAsync(PostgresTenancyFixture fixture, World world, string? action = null) =>
        fixture.ScalarAsync<long>(
            world.Database,
            action is null
                ? $"select count(*) from public.audit_log where org_id = '{world.Org}' and action like 'authoring.role_profile.%'"
                : $"select count(*) from public.audit_log where org_id = '{world.Org}' and action = '{action}'");

    /// <summary>The org's idempotency rows (a refused request must leave none).</summary>
    internal static Task<long> IdempotencyCountAsync(PostgresTenancyFixture fixture, World world) =>
        fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.idempotency_record where org_id = '{world.Org}'");

    /// <summary>Every audit row of the org as one text, for "no text anywhere" checks.</summary>
    internal static Task<string> AuditTextAsync(PostgresTenancyFixture fixture, World world) =>
        fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select coalesce(string_agg(row_to_json(a)::text, E'\n'), '')
            from public.audit_log a
            where org_id = '{world.Org}'
            """);

    /// <summary>One audit row of the profile actions, as the table stores it.</summary>
    internal sealed record AuditRow(
        string Action,
        string ObjectType,
        string ObjectId,
        string ActorType,
        string ActorId,
        string? BeforeHash,
        string? AfterHash,
        string Metadata);

    /// <summary>The newest audit row of one profile action for the org.</summary>
    internal static async Task<AuditRow> LatestAuditAsync(PostgresTenancyFixture fixture, World world, string action)
    {
        var row = await fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select coalesce(object_type, '-') || '|' || coalesce(object_id, '-') || '|' || actor_type || '|' || actor_id
                   || '|' || coalesce(encode(before_hash, 'hex'), 'null') || '|' || coalesce(encode(after_hash, 'hex'), 'null')
                   || '|' || coalesce(metadata::text, '')
            from public.audit_log
            where org_id = '{world.Org}' and action = '{action}'
            order by seq desc limit 1
            """);
        var parts = row.Split('|', 7);

        return new AuditRow(
            action, parts[0], parts[1], parts[2], parts[3],
            parts[4] == "null" ? null : parts[4],
            parts[5] == "null" ? null : parts[5],
            parts[6]);
    }

    /// <summary>Reads one stored version back from its columns.</summary>
    internal static async Task<StoredVersion> StoredAsync(PostgresTenancyFixture fixture, World world, Guid profile, int versionNo)
    {
        var json = await fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select json_build_object(
                     'content', content, 'retired', retired, 'hash', content_hash,
                     'author', author_membership_id, 'reason', reason)::text
            from public.role_profile_version
            where org_id = '{world.Org}' and profile_id = '{profile}' and version_no = {versionNo}
            """);
        var row = JsonNode.Parse(json)!.AsObject();

        return new StoredVersion(
            row["content"]!.AsObject(),
            row["retired"]!.GetValue<bool>(),
            row["hash"]!.GetValue<string>(),
            Guid.Parse(row["author"]!.GetValue<string>()),
            row["reason"]?.GetValue<string>());
    }

    /// <summary>The membership a user holds in the world's org.</summary>
    internal static Task<Guid> MembershipAsync(PostgresTenancyFixture fixture, World world, Guid user) =>
        fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.membership where org_id = '{world.Org}' and user_id = '{user}'");

    /// <summary>An active member of the org holding one built-in role, seeded as the owner.</summary>
    internal static Task<Guid> AddMemberAsync(PostgresTenancyFixture fixture, World world, string? roleCode) =>
        RegistryApi.AddMemberAsync(fixture, world.Database, world.Org, roleCode);

    /// <summary>The relational state a refusal must leave untouched.</summary>
    internal sealed record Counts(long Identities, long Versions, long Audits, long Idempotency);

    /// <summary>The org's identity, version, profile-audit and idempotency row counts.</summary>
    internal static async Task<Counts> CountsAsync(PostgresTenancyFixture fixture, World world) =>
        new(
            await IdentityCountAsync(fixture, world),
            await VersionCountAsync(fixture, world),
            await AuditCountAsync(fixture, world),
            await IdempotencyCountAsync(fixture, world));

    /// <summary>Asserts a refused request left the identities, versions, audit trail and idempotency table as they were.</summary>
    internal static async Task AssertUnchangedAsync(PostgresTenancyFixture fixture, World world, Counts before)
    {
        (await IdentityCountAsync(fixture, world)).ShouldBe(before.Identities, "no identity was written");
        (await VersionCountAsync(fixture, world)).ShouldBe(before.Versions, "no version was written");
        (await AuditCountAsync(fixture, world)).ShouldBe(before.Audits, "nothing was audited");
        (await IdempotencyCountAsync(fixture, world)).ShouldBe(before.Idempotency, "the begin row rolled back with the refusal");
    }

    /// <summary>The error pointer of one document member or the reason.</summary>
    internal static string ErrorPath(string member) => member == "reason" ? "/reason" : $"/content/{member}";

    /// <summary>A create body carrying <paramref name="value"/> in one member (<c>reason</c> at the root).</summary>
    internal static JsonObject CreateWith(string member, string value)
    {
        var document = Document();
        if (member == "reason")
        {
            return CreateBody(document, value);
        }

        document[member] = value;

        return CreateBody(document);
    }

    /// <summary>A save body carrying <paramref name="value"/> in one member (<c>reason</c> at the root).</summary>
    internal static JsonObject SaveWith(string member, string value, bool retired = false)
    {
        var document = Document();
        if (member == "reason")
        {
            // The content must differ from the stored one, or the server answers a 200 no-op and the reason is never judged or stored.
            document["description"] = "Reviews release checklists and their evidence";

            return SaveBody(document, retired, value);
        }

        document[member] = value;

        return SaveBody(document, retired);
    }

    /// <summary>The stored value of one member or the reason.</summary>
    internal static string? StoredValue(StoredVersion stored, string member) =>
        member == "reason" ? stored.Reason : stored.Content[member]?.GetValue<string>();

    /// <summary>Inserts one platform template as the database owner would; returns its id.</summary>
    /// <param name="fixture">The harness fixture.</param>
    /// <param name="database">The database (a dedicated one: the catalogue is not tenant data).</param>
    /// <param name="code">The seed code.</param>
    /// <param name="outputKind"><c>checklist</c> or <c>test_case</c>.</param>
    /// <param name="locale"><c>vi</c> or <c>en</c>.</param>
    /// <param name="defaults">The profile defaults; a valid document when null.</param>
    /// <param name="seedVersion">The seed version.</param>
    internal static async Task<Guid> SeedTemplateAsync(
        PostgresTenancyFixture fixture,
        string database,
        string code,
        string outputKind = "checklist",
        string locale = "en",
        JsonObject? defaults = null,
        int seedVersion = 1)
    {
        defaults ??= Document(name: "Seed " + code, language: locale);
        var id = Guid.CreateVersion7();
        var hash = HashOf(defaults);

        await fixture.ExecuteAsync(
            database,
            $"""
            insert into public.role_prompt_template
              (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
            values ('{id}', '{code}', {seedVersion}, '{outputKind}', '{locale}', 'Seed body text of {code}',
                    '{defaults.ToJsonString().Replace("'", "''", StringComparison.Ordinal)}'::jsonb, '{hash}', 'test seed')
            """);

        return id;
    }
}
