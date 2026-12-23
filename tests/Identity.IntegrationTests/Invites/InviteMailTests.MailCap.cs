using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Invites;

/// <summary>
/// The invite-mail cap end to end: an over-cap invite still succeeds and audits with no outbox row or sealed
/// token, mail off keeps the existing outbox row and reports <c>mail_queued=false</c>, and parallel resends never
/// queue more than three mails for one address.
/// </summary>
public sealed partial class InviteMailTests
{
    [Fact]
    public async Task InviteCreate_OverMailCap_SucceedsWithMailQueuedFalseAndNoOutboxOrSealedToken()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"capped-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        for (var index = 0; index < 3; index++)
        {
            await ScalarOwnerAsync<int>(
                """
                insert into public.invite_mail_admission (org_id, recipient_hash)
                values (@org, sha256(convert_to(lower(btrim(@email)), 'UTF8')))
                returning 1
                """,
                ("org", org),
                ("email", email));
        }

        using var response = await PostInviteAsync(client, org, email, "create-over-cap");
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        using var document = JsonDocument.Parse(body);
        var id = document.RootElement.GetProperty("id").GetGuid();
        document.RootElement.GetProperty("invite_token").GetString().ShouldNotBeNullOrWhiteSpace();
        document.RootElement.GetProperty("mail_queued").GetBoolean().ShouldBeFalse("the cap refused the mail");

        (await SealedCountAsync(org, id)).ShouldBe(0);
        (await OutboxCountAsync(org)).ShouldBe(0, "over the cap no invite notify row is filed");
        (await VerifyChainAsync(org)).ShouldBeNull("the over-cap invite still leaves an intact audit chain");
    }

    [Fact]
    public async Task InviteCreate_MailOff_ReportsMailQueuedFalseAndKeepsOutboxRow()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"mailoff-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null, emailEnabled: false);
        using var client = factory.CreateClient();

        using var response = await PostInviteAsync(client, org, email, "create-mail-off");
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        using var document = JsonDocument.Parse(body);
        var id = document.RootElement.GetProperty("id").GetGuid();
        document.RootElement.GetProperty("mail_queued").GetBoolean().ShouldBeFalse();

        (await SealedCountAsync(org, id)).ShouldBe(0);
        (await OutboxCountAsync(org)).ShouldBe(1, "with mail off the outbox row is filed as before");
    }

    [Fact]
    public async Task InviteResends_Parallel_QueueNoMoreThanThreeMailsForAddress()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"parallel-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        using var create = await PostInviteAsync(client, org, email, "create-parallel");
        var createdBody = await create.Content.ReadAsStringAsync(Token);
        create.StatusCode.ShouldBe(HttpStatusCode.Created, createdBody);
        using var created = JsonDocument.Parse(createdBody);
        var id = created.RootElement.GetProperty("id").GetGuid();
        created.RootElement.GetProperty("mail_queued").GetBoolean().ShouldBeTrue();

        var pending = Enumerable.Range(0, 6)
            .Select(index => PostIdempotentAsync(
                client,
                $"/v1/orgs/{org}/memberships/{id}/resend",
                $"resend-parallel-{index}",
                Token))
            .ToArray();
        var responses = await Task.WhenAll(pending);
        var accepted = 0;
        var queued = 0;

        foreach (var response in responses)
        {
            var body = await response.Content.ReadAsStringAsync(Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                accepted++;
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.GetProperty("mail_queued").GetBoolean())
                {
                    queued++;
                }
            }
            else
            {
                response.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
            }
        }

        accepted.ShouldBeGreaterThan(0, "at least one of the racing resends goes through");
        queued.ShouldBe(Math.Min(2, accepted), "the create already spent one of the three address slots");
        var outbox = await OutboxCountAsync(org);
        var admissions = await ScalarOwnerAsync<long>(
            "select count(*) from public.invite_mail_admission where org_id = @org",
            ("org", org));
        outbox.ShouldBe(admissions, "every admitted mail has exactly one notify row");
        outbox.ShouldBe(1 + queued);
        (await VerifyChainAsync(org)).ShouldBeNull("racing resends leave an intact audit chain");
    }

    private static async Task<HttpResponseMessage> PostInviteAsync(
        HttpClient client,
        Guid org,
        string email,
        string idempotencyKey)
    {
        using var content = new StringContent(
            "{\"email\":" + JsonSerializer.Serialize(email) + "}",
            Encoding.UTF8,
            "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/orgs/{org}/memberships")
        {
            Content = content,
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request, Token);
    }

    private Task<long> OutboxCountAsync(Guid org) =>
        ScalarOwnerAsync<long>(
            "select count(*) from public.outbox where org_id = @org and task_type = 'identity.invite.notify'",
            ("org", org));

    private async Task<AuditChainFinding?> VerifyChainAsync(Guid orgId)
    {
        await using var scope = await Fixture.BeginTenantScopeAsync(
            orgId, readOnlyTransaction: true, cancellationToken: Token);
        return await new AuditChainVerifier(scope.Db).VerifyAsync(orgId, Token);
    }
}
