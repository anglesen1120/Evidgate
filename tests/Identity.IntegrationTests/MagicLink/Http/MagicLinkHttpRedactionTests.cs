using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Testing;
using Identity.IntegrationTests.Sessions.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// Acceptance (h): neither the two new tables, the audit rows, the captured logs, nor the metric tags ever
/// carry the token, the link, the magic cookie value or the address — including when the mail seam throws —
/// and the <c>auth.login</c> rows of a magic-link sign-in carry <c>provider = email</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpRedactionTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task Tables_Audit_Logs_And_Metric_Tags_Carry_No_Token_Link_Cookie_Or_Address()
    {
        var mail = new CapturingMagicLinkMail();
        var logs = new CapturingLogProvider();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail, logProvider: logs);
        using var client = host.CreateClient();
        const string address = "member-redaction@example.test";
        await SeedActiveMemberAsync(address);

        var tagValues = new ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                && instrument.Name.StartsWith("evidgate_magic_link", StringComparison.Ordinal))
            {
                meter.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                tagValues.Enqueue($"{tag.Key}={tag.Value}");
            }
        });
        listener.Start();

        var spanText = new ConcurrentQueue<string>();
        using var spans = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => spanText.Enqueue(string.Join(
                ' ',
                activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}")
                    .Concat(activity.Events.SelectMany(entry => entry.Tags).Select(tag => $"{tag.Key}={tag.Value}"))
                    .Append(activity.DisplayName)
                    .Append(activity.StatusDescription))),
        };
        ActivitySource.AddActivityListener(spans);

        logs.Clear();
        using var requested = await RequestAsync(client, address);
        requested.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var magicCookie = MagicCookieValue(requested)!;
        mail.Messages.Count.ShouldBe(1);
        var message = mail.Messages[0];
        var token = TokenOf(message);
        string[] secrets = [token, message.Link, magicCookie, address];

        var requestText = await requested.Content.ReadAsStringAsync(Token);
        foreach (var secret in secrets)
        {
            requestText.ShouldNotContain(secret);
        }

        using var verified = await VerifyAsync(client, token, magicCookie);
        verified.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var tableText = await OwnerScalarTextAsync(
            """
            select coalesce(string_agg(c::text, ' '), '')
              from public.magic_link_challenge c
            union all
            select coalesce(string_agg(t::text, ' '), '')
              from public.magic_link_throttle t
              union all
              select coalesce(string_agg(a::text, ' '), '')
              from public.audit_log a
              union all
              select coalesce(string_agg(n::text, ' '), '')
              from public.notification n
              union all
              select coalesce(string_agg(o::text, ' '), '')
              from public.outbox o
              union all
              select coalesce(string_agg(p::text, ' '), '')
              from public.notification_preference p
              union all
              select coalesce(string_agg(s::text, ' '), '')
              from public.email_suppression s
              union all
              select coalesce(string_agg(i::text, ' '), '')
              from public.invite_mail_admission i
            """);
        var logText = string.Join('\n', logs.Entries.Select(entry => entry.Message + " " + entry.Category));
        var tagText = string.Join('\n', tagValues);
        var traceText = string.Join('\n', spanText);
        traceText.ShouldNotBeEmpty("the request spans must have been captured");
        foreach (var secret in secrets)
        {
            tableText.ShouldNotContain(secret, Case.Insensitive);
            logText.ShouldNotContain(secret, Case.Insensitive);
            tagText.ShouldNotContain(secret, Case.Insensitive);
            traceText.ShouldNotContain(secret, Case.Insensitive);
        }

        var tags = tagValues.ToList();
        tags.ShouldNotBeEmpty("the metric listener must have captured the magic-link counters");
        tags.ShouldAllBe(
            tag => tag.StartsWith("outcome=", StringComparison.Ordinal)
                || tag.StartsWith("result=", StringComparison.Ordinal),
            "only the closed outcome and result labels may travel");
        var outcomes = tags.Where(tag => tag.StartsWith("outcome=", StringComparison.Ordinal))
            .Select(tag => tag["outcome=".Length..]).Distinct().ToList();
        outcomes.ShouldContain("accepted");
        outcomes.ShouldContain("ok");
        string[] closed = ["accepted", "throttled_ip", "invalid", "ok", "wrong_browser", "gone", "no_membership", "disabled"];
        outcomes.ShouldBeSubsetOf(closed);
        var results = tags.Where(tag => tag.StartsWith("result=", StringComparison.Ordinal))
            .Select(tag => tag["result=".Length..]).Distinct().ToList();
        results.ShouldBeSubsetOf(["sent", "failed", "dropped", "suppressed"]);

        var loginProviders = await OwnerTextListAsync(
            "select coalesce(metadata->>'provider', '') from public.audit_log where action = 'auth.login'");
        loginProviders.ShouldContain("email");
        (await OwnerScalarAsync("select count(*) from public.audit_log where action = 'auth.magic_link_requested'")).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Seam_Throw_Keeps_The_202_And_Logs_Only_The_Exception_Type()
    {
        var mail = new CapturingMagicLinkMail();
        var logs = new CapturingLogProvider();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail, logProvider: logs);
        using var client = host.CreateClient();
        const string address = "member-seam@example.test";
        await SeedActiveMemberAsync(address);

        const string canary = "SEAM-LINK-CANARY-7f3a";
        mail.ThrowOnPost = new InvalidOperationException($"delivery failed for {address} {canary}");
        logs.Clear();

        using var response = await RequestAsync(client, address);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, "a seam failure must not change the 202");
        (await response.Content.ReadAsStringAsync(Token)).Trim().ShouldBe("{}");
        mail.Messages.ShouldBeEmpty("the throwing seam recorded nothing");

        var logText = string.Join('\n', logs.Entries.Select(entry => entry.Message));
        logText.ShouldContain(nameof(InvalidOperationException), Case.Sensitive);
        logText.ShouldNotContain(address, Case.Insensitive);
        logText.ShouldNotContain(canary, Case.Insensitive);
        logText.ShouldNotContain("delivery failed", Case.Insensitive);
    }

    private async Task<string> OwnerScalarTextAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(Token);
        var parts = new List<string>();
        while (await reader.ReadAsync(Token))
        {
            parts.Add(reader.GetString(0));
        }

        return string.Join(' ', parts);
    }

    private async Task<IReadOnlyList<string>> OwnerTextListAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(Token);
        var parts = new List<string>();
        while (await reader.ReadAsync(Token))
        {
            parts.Add(reader.GetString(0));
        }

        return parts;
    }
}
