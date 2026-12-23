using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Shared values for the AI settings suites: catalog, provider endpoint and synthetic markers.</summary>
internal static class AiSettingsDefaults
{
    internal const string ProviderBaseAddress = "https://provider.evidgate.test/v1/";
    internal const string ProviderHost = "provider.evidgate.test";
    internal const string CatalogVersion = "catalog-ai-settings";
    internal const string Catalog =
        "small-one=100000,large-one=200000,small-two=150000,large-two=300000";
    internal const string BaselineSmall = "small-one";
    internal const string BaselineLarge = "large-one";
    internal const string NewSmall = "small-two";
    internal const string NewLarge = "large-two";
    internal const long BaselineCapMicro = 900_000_000;
    internal const string AiPath = "/internal/operator/ai";
    internal const string AiSettingsPath = "/internal/operator/settings/ai";
    internal const string SpendSettingsPath = "/internal/operator/settings/ai.spend";
    internal const string CapPath = "/internal/operator/ai-spend/global-cap";
    internal const string SwitchPath = "/internal/operator/healing/switch";

    internal static string Marker(string label) =>
        "evidgate-synthetic-ai-key-" + label + "-" + Guid.CreateVersion7().ToString("N");

    internal static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static Dictionary<string, string?> Config(
        string? environmentKey,
        string? small = BaselineSmall,
        string? large = BaselineLarge)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Authoring:Generation:Routing:Catalog"] = Catalog,
            ["EVIDGATE:Authoring:Generation:Routing:CatalogVersion"] = CatalogVersion,
            ["EVIDGATE:Healing:Llm:Provider"] = "http",
            ["EVIDGATE:Healing:Llm:BaseAddress"] = ProviderBaseAddress,
            ["EVIDGATE:Healing:Llm:ApiKeySecret"] = SecretNames.HealingLlmApiKey,
            ["EVIDGATE:Healing:Llm:GlobalDailyCapMicro"] =
                BaselineCapMicro.ToString(CultureInfo.InvariantCulture),
        };
        if (small is not null)
        {
            values["EVIDGATE:Authoring:Generation:Routing:SmallModel"] = small;
        }

        if (large is not null)
        {
            values["EVIDGATE:Authoring:Generation:Routing:LargeModel"] = large;
        }

        if (environmentKey is not null)
        {
            values[SecretNames.ToConfigurationKey(SecretNames.HealingLlmApiKey)] = environmentKey;
        }

        return values;
    }

    internal static SettingsHostConfig HostConfig(
        FakeProviderHandler handler,
        Dictionary<string, string?>? extra = null,
        CapturingLoggerProvider? logs = null,
        bool listen = true,
        TimeSpan? poll = null) =>
        new()
        {
            Extra = extra ?? Config(Marker("env")),
            Logs = logs,
            Listen = listen,
            PollInterval = poll,
            Services = services =>
            {
                services.AddHttpClient("HttpHealingLlmProvider")
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
                services.AddHttpClient("healing-llm-key-check")
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
            },
        };
}

/// <summary>One request the fake provider received: its bearer key and the body's model fields.</summary>
internal sealed record ProviderCall(
    string? Key,
    string? Model,
    string? PromptVersion,
    int? MaxTokens)
{
    internal bool IsKeyCheck => PromptVersion == "key_check" || MaxTokens == 1;
}

/// <summary>A fake provider endpoint that records every key, model and prompt version it is sent.</summary>
internal sealed class FakeProviderHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<ProviderCall> _calls = new();

    internal Func<ProviderCall, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Responder
    {
        get;
        set;
    }

    internal IReadOnlyList<ProviderCall> Calls => [.. _calls];

    internal IReadOnlyList<ProviderCall> KeyChecks => [.. _calls.Where(call => call.IsKeyCheck)];

    internal IReadOnlyList<ProviderCall> GatewayCalls => [.. _calls.Where(call => !call.IsKeyCheck)];

    internal static HttpResponseMessage KeyCheckOk() =>
        Json(HttpStatusCode.OK, """{"content":"ok","tokens":1,"cost":0}""");

    internal static HttpResponseMessage GatewayOk() =>
        Json(
            HttpStatusCode.OK,
            """{"content":"{\"items\":[{\"title\":\"Open the cart\",\"requirement_refs\":[]}]}","tokens":12,"cost":0.01}""");

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal static HttpResponseMessage DefaultResponse(ProviderCall call) =>
        call.IsKeyCheck ? KeyCheckOk() : GatewayOk();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);
        var call = Parse(request, body);
        _calls.Enqueue(call);
        return Responder is { } responder
            ? await responder(call, request, cancellationToken)
            : DefaultResponse(call);
    }

    private static ProviderCall Parse(HttpRequestMessage request, string body)
    {
        string? model = null;
        string? promptVersion = null;
        int? maxTokens = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("model", out var modelValue)
                        && modelValue.ValueKind == JsonValueKind.String)
                    {
                        model = modelValue.GetString();
                    }

                    if (root.TryGetProperty("prompt_version", out var promptValue)
                        && promptValue.ValueKind == JsonValueKind.String)
                    {
                        promptVersion = promptValue.GetString();
                    }

                    if (root.TryGetProperty("max_tokens", out var tokensValue)
                        && tokensValue.TryGetInt32(out var tokens))
                    {
                        maxTokens = tokens;
                    }
                }
            }
            catch (JsonException)
            {
                // A malformed probe body is still recorded; the responder decides the status.
            }
        }

        var key = request.Headers.Authorization is { Scheme: "Bearer" } authorization
            ? authorization.Parameter
            : null;
        return new ProviderCall(key, model, promptVersion, maxTokens);
    }
}

/// <summary>HTTP helpers for the AI settings, cap and switch routes plus the composed view.</summary>
internal static class AiSettingsHttp
{
    internal static string PublishJson(string small, string large, string? key = null)
    {
        var secrets = key is null
            ? string.Empty
            : ",\"secrets\":"
                + JsonSerializer.Serialize(
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [AiSettingsContract.ProviderKey] = key,
                    });
        return $$"""{"fields":{"small_model":{{JsonSerializer.Serialize(small)}},"large_model":{{JsonSerializer.Serialize(large)}}}{{secrets}}}""";
    }

    internal static Task<SettingsAnswer> ViewAiAsync(SettingsActor actor) =>
        SettingsApi.SendOperatorAsync(actor, HttpMethod.Get, AiSettingsDefaults.AiPath);

    internal static Task<SettingsAnswer> PublishAiAsync(
        SettingsActor actor, string? ifMatch, string small, string large, string? key = null) =>
        SettingsApi.SendOperatorAsync(
            actor,
            HttpMethod.Put,
            AiSettingsDefaults.AiSettingsPath,
            PublishJson(small, large, key),
            ifMatch);

    internal static Task<SettingsAnswer> PutCapAsync(SettingsActor actor, string? ifMatch, long cap) =>
        SettingsApi.SendOperatorAsync(
            actor,
            HttpMethod.Put,
            AiSettingsDefaults.CapPath,
            $$"""{"daily_cap_micro":{{cap.ToString(CultureInfo.InvariantCulture)}}}""",
            ifMatch);

    internal static Task<SettingsAnswer> PutCapJsonAsync(SettingsActor actor, string? ifMatch, string json) =>
        SettingsApi.SendOperatorAsync(actor, HttpMethod.Put, AiSettingsDefaults.CapPath, json, ifMatch);

    internal static Task<SettingsAnswer> SwitchAsync(
        SettingsActor actor,
        string? ifMatch,
        string? mode,
        string? reason = null,
        string? requestId = null,
        bool proof = true) =>
        SettingsApi.SendRawAsync(
            actor.Client,
            HttpMethod.Post,
            AiSettingsDefaults.SwitchPath,
            request =>
            {
                request.Headers.TryAddWithoutValidation(
                    "Cookie",
                    proof
                        ? actor.Signed.CookieHeader
                        : $"{OperatorSessions.CookieName}={actor.Signed.SessionCookie}");
                if (proof)
                {
                    request.Headers.TryAddWithoutValidation("Origin", OperatorHttpTestHost.Origin);
                    request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", actor.Signed.XsrfToken);
                }

                if (requestId is not null)
                {
                    request.Headers.TryAddWithoutValidation("X-Request-Id", requestId);
                }
            },
            JsonSerializer.Serialize(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["mode"] = mode,
                    ["reason"] = reason,
                }),
            ifMatch);

    internal static string SettingsEtag(SettingsAnswer view) =>
        view.Json.GetProperty("settings").GetProperty("etag").GetString()!;

    internal static string CapEtag(SettingsAnswer view) =>
        view.Json.GetProperty("daily_cap").GetProperty("etag").GetString()!;

    internal static JsonElement SystemSwitch(SettingsAnswer view) => view.Json.GetProperty("system_switch");

    internal static string? ProblemPath(SettingsAnswer answer) => ProblemDetail(answer, "path");

    internal static string? ProblemReason(SettingsAnswer answer) => ProblemDetail(answer, "reason");

    private static string? ProblemDetail(SettingsAnswer answer, string name)
    {
        if (!answer.Json.TryGetProperty("error", out var error)
            || !error.TryGetProperty("details", out var details)
            || details.ValueKind != JsonValueKind.Array
            || details.GetArrayLength() == 0
            || !details[0].TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.GetString();
    }
}

/// <summary>The seeded tenant and project used for gateway and switch tests.</summary>
internal sealed record AiTenant(Guid OrgId, Guid ProjectId);

/// <summary>Seeds a tenant and project admitted to the HTTP provider and places admitted gateway calls.</summary>
internal static class AiSettingsGateway
{
    internal static async Task<AiTenant> SeedTenantAsync(
        OperatorHttpTestHost host,
        long balanceMicro = 500_000_000,
        long periodSpentMicro = 0)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var orgText = org.ToString("D");
        var projectText = project.ToString("D");
        await host.ExecuteOwnerSqlAsync(
            """
            begin;
            insert into public.organization (id, name, slug)
            values (@org, @org_name, @org_slug);
            insert into public.project (id, org_id, name, slug, case_prefix)
            values (@project, @org, @project_name, @project_slug, @prefix);
            select set_config('evidgate.org_id', @org_text, true);
            select set_config('evidgate.project_id', @project_text, true);
            insert into public.healing_optin
              (id, org_id, provider, state, scope, requested_by, requested_at, requested_expires_at,
               approved_by, approved_at, test_data_only_acknowledged)
            values (@optin, @org, @provider, 'active', '{"all": true}'::jsonb, @requested_by,
                    now() - interval '1 hour', now() + interval '30 days', @approved_by, now(), true);
            insert into public.ai_credit_account
              (id, org_id, balance_micro, reserved_micro, period_cap_micro, period_start, period_spent_micro)
            values (@account, @org, @balance, 0, null, date_trunc('month', now() at time zone 'utc')::date, @spent);
            insert into public.healing_llm_budget
              (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens, used_cost, used_tokens)
            values (@budget, @org, @project, 'daily', (now() at time zone 'utc')::date, 1000, 10000000, 0, 0);
            commit;
            """,
            ("org", org), ("org_name", "ai-org-" + orgText[..8]), ("org_slug", "ai-org-" + orgText),
            ("project", project), ("project_name", "ai-project-" + projectText[..8]),
            ("project_slug", "ai-project-" + projectText),
            ("prefix", "A" + projectText[^4..].ToUpperInvariant()),
            ("org_text", orgText), ("project_text", projectText),
            ("provider", AiSettingsDefaults.ProviderHost), ("optin", Guid.CreateVersion7()),
            ("requested_by", Guid.CreateVersion7()), ("approved_by", Guid.CreateVersion7()),
            ("account", Guid.CreateVersion7()), ("balance", balanceMicro), ("spent", periodSpentMicro),
            ("budget", Guid.CreateVersion7()));
        return new AiTenant(org, project);
    }

    internal static AuthoringLlmCall Call(Guid projectId, string model) => new(
        projectId, model, "checklist.v1", "Write one checklist item for the cart.",
        [new AuthoringLlmInput("record-1", "Open the cart and pay.")], AuthoringOutputSchema.ChecklistV1);

    internal static async Task<AuthoringLlmRefusal?> CheckAccessAsync(
        OperatorHttpTestHost host, AiTenant tenant)
    {
        using var services = host.Services.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        var token = TestContext.Current.CancellationToken;
        await using var scope = await scopes.BeginAsync(
            tenant.OrgId, tenant.ProjectId, readOnlyTransaction: true, token);
        return await gateway.CheckAccessAsync(tenant.ProjectId, token);
    }

    internal static async Task<AuthoringLlmReply> InvokeAsync(
        OperatorHttpTestHost host, AiTenant tenant, string model)
    {
        using var services = host.Services.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();
        return await gateway.InvokeAsync(
            tenant.OrgId, Call(tenant.ProjectId, model), TestContext.Current.CancellationToken);
    }

    internal static async Task<AuthoringLlmReply> InvokeAdmittedAsync(
        OperatorHttpTestHost host, AiTenant tenant, string model)
    {
        (await CheckAccessAsync(host, tenant)).HasValue.ShouldBeFalse("the project is admitted to call the provider");
        var reply = await InvokeAsync(host, tenant, model);
        reply.RefusalReason.ShouldBeNull();
        return reply;
    }
}

/// <summary>One switch audit row, as the console and psql paths write it.</summary>
internal sealed record SwitchAuditRow(
    string Action,
    string? OldMode,
    string NewMode,
    int Version,
    string? RequestId);

/// <summary>Database snapshots and fault helpers for the AI settings and switch routes.</summary>
internal static class AiSettingsDb
{
    internal sealed record Snapshot(
        SettingsState Ai,
        SettingsState Spend,
        string SwitchState,
        long Audits,
        long SecretVersions);

    internal static async Task<Snapshot> SnapshotAsync(DatabaseFixture database)
    {
        var ai = await SettingsDb.StateAsync(database, AiSettingsContract.Group);
        var spend = await SettingsDb.StateAsync(database, AiSettingsContract.SpendGroup);
        var switchState = await SettingsDb.ScalarAsync<string>(
            database,
            """
            select coalesce(string_agg(scope || ':' || coalesce(mode, '') || ':' || version::text || ':'
                                      || coalesce(reason, ''), ',' order by scope, id), '')
              from public.healing_switch
            """);
        var audits = await SettingsDb.ScalarAsync<long>(
            database, "select count(*) from public.platform_operator_audit");
        var secretVersions = await SettingsDb.ScalarAsync<long>(
            database,
            "select count(*) from public.platform_secret_version where group_name in (@ai, @spend)",
            ("ai", AiSettingsContract.Group),
            ("spend", AiSettingsContract.SpendGroup));
        return new Snapshot(ai, spend, switchState, audits, secretVersions);
    }

    internal static Task InjectAiAuditFailureAsync(OperatorHttpTestHost host) => host.ExecuteSuperuserSqlAsync(
        """
        create or replace function public.ai_settings_fail_audit() returns trigger
        language plpgsql set search_path = '' as $$
        begin
          if new.action = 'platform_setting.publish' and new.setting_group = 'ai' then
            raise exception 'injected ai audit failure' using errcode = '23514';
          end if;
          return new;
        end
        $$;
        drop trigger if exists ai_settings_fail_audit on public.platform_operator_audit;
        create trigger ai_settings_fail_audit before insert on public.platform_operator_audit
          for each row execute function public.ai_settings_fail_audit();
        """);

    internal static Task RemoveAiAuditFailureAsync(OperatorHttpTestHost host) => host.ExecuteSuperuserSqlAsync(
        """
        drop trigger if exists ai_settings_fail_audit on public.platform_operator_audit;
        drop function if exists public.ai_settings_fail_audit();
        """);

    internal static Task<long> ActiveSecretCountAsync(DatabaseFixture database) =>
        SettingsDb.ScalarAsync<long>(
            database,
            "select count(*) from public.platform_secret_version where group_name = @group and slot = @slot and state = 'active'",
            ("group", AiSettingsContract.Group),
            ("slot", AiSettingsContract.ProviderKey));

    internal static Task<Guid> ActiveSecretIdAsync(DatabaseFixture database) =>
        SettingsDb.ScalarAsync<Guid>(
            database,
            "select id from public.platform_secret_version where group_name = @group and slot = @slot and state = 'active'",
            ("group", AiSettingsContract.Group),
            ("slot", AiSettingsContract.ProviderKey));

    internal static Task<string> SecretStatesAsync(DatabaseFixture database) =>
        SettingsDb.ScalarAsync<string>(
            database,
            """
            select coalesce(string_agg(state || ':' || count, ',' order by state), '')
              from (select state, count(*)::text as count
                      from public.platform_secret_version
                     where group_name = @group and slot = @slot
                     group by state) s
            """,
            ("group", AiSettingsContract.Group),
            ("slot", AiSettingsContract.ProviderKey));

    internal static async Task<SwitchAuditRow[]> SwitchAuditRowsAsync(DatabaseFixture database, Guid actorId)
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(database);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select action, old_mode, new_mode, version, request_id
              from public.platform_operator_audit
             where actor = @actor and action in ('healing.switch.system_set', 'healing.switch.console_set')
             order by action, version, id
            """;
        command.Parameters.AddWithValue("@actor", actorId);
        var token = TestContext.Current.CancellationToken;
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<SwitchAuditRow>();
        while (await reader.ReadAsync(token))
        {
            rows.Add(new SwitchAuditRow(
                reader.GetString(0),
                await reader.IsDBNullAsync(1, token) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                await reader.IsDBNullAsync(4, token) ? null : reader.GetString(4)));
        }

        return [.. rows];
    }
}
