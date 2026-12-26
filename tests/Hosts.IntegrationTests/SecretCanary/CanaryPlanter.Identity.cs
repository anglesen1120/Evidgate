using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Identity.Login.MagicLink;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The machine identities and the sign-in credentials: service identity key and rotation, the agent token it
/// exchanges for, an invitation, a magic link, both session cookies and a value-shaped customer secret reference.
/// </summary>
internal sealed class IdentityPlanter : CanaryPlanter
{
    private const string MagicCookie = "__Host-evidgate_magic";

    private readonly MagicMailCapture _magicMail = new();

    internal override string Name => "identity";

    internal override void Configure(CanaryHostSetup setup) =>
        setup.Services.Add(services =>
        {
            services.RemoveAll<IMagicLinkMail>();
            services.AddSingleton<IMagicLinkMail>(_magicMail);
        });

    internal override async Task PlantAsync(CanaryWorld world)
    {
        var admin = await world.TenantAdminAsync();
        world.Register(Canary.Of(CanaryClasses.SessionCookie, "tenant-cookie", admin.SessionCookieValue));
        world.Ledger.Prove(CanaryClasses.SessionCookie, await world.CountAsync("select count(*) from public.session") > 0
            ? "a session row exists (the peppered HMAC of the cookie value the sign-in handed out)"
            : "NOT PLANTED: no session row");

        await PlantServiceIdentityAsync(world, admin);
        await PlantInviteAsync(world, admin);
        await PlantMagicLinkAsync(world, admin);
        await PlantSecretRefAsync(world, admin);
    }

    private static async Task PlantServiceIdentityAsync(CanaryWorld world, CanaryActor admin)
    {
        var path = $"/v1/orgs/{admin.OrgId}/service-identities";
        var pool = Guid.CreateVersion7();
        await world.ExecuteAsync(
            "insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability) values (@id, @org, 'canary-pool', 1, '{}'::jsonb)",
            ("id", pool), ("org", admin.OrgId!.Value));
        var create = await world.SendAsync("service identity create", admin, HttpMethod.Post, path, JsonSerializer.Serialize(new { name = "canary-ci-agent", pool_id = pool }));
        var pem = create.Text("bundle", "private_key") ?? throw new InvalidOperationException($"service identity create answered {(int)create.Status}: {create.Body}");
        world.Issued(create, CanaryClasses.ServiceIdentity, "created", pem);
        world.Ledger.Register(Canary.Pem(CanaryClasses.ServiceIdentity, "created-lines", pem));
        create.Issues.Add(CanaryClasses.ServiceIdentity + "/created-lines");
        var id = Guid.Parse(create.Text("id")!);

        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        await ExchangeAsync(world, id, key, "urn:evidgate:agents:token", "agent");
        await world.SendAsync("agent exchange wrong key", null, HttpMethod.Post, "/v1/agents/token",
            JsonSerializer.Serialize(new { assertion = CanaryAssertions.Sign(ECDsa.Create(ECCurve.NamedCurves.nistP256), id, "urn:evidgate:agents:token") }));

        var rotate = await world.SendAsync("service identity rotate", admin, HttpMethod.Post, $"/v1/service-identities/{id}/rotate", "{}");
        var rotated = rotate.Text("bundle", "private_key") ?? throw new InvalidOperationException($"service identity rotate answered {(int)rotate.Status}: {rotate.Body}");
        world.Issued(rotate, CanaryClasses.ServiceIdentity, "rotated", rotated);
        world.Ledger.Register(Canary.Pem(CanaryClasses.ServiceIdentity, "rotated-lines", rotated));
        rotate.Issues.Add(CanaryClasses.ServiceIdentity + "/rotated-lines");

        await world.SendAsync("service identity revoke", admin, HttpMethod.Delete, $"/v1/service-identities/{id}");
        await world.SendAsync("agent exchange revoked", null, HttpMethod.Post, "/v1/agents/token",
            JsonSerializer.Serialize(new { assertion = CanaryAssertions.Sign(key, id, "urn:evidgate:agents:token") }));
        world.Ledger.Prove(CanaryClasses.ServiceIdentity, await world.CountAsync("select count(*) from public.service_identity") > 0
            ? "a service_identity row exists (public key and fingerprint only; the private key was returned once)"
            : "NOT PLANTED: no service_identity row");
    }

    private static async Task ExchangeAsync(CanaryWorld world, Guid id, ECDsa key, string audience, string label)
    {
        var assertion = CanaryAssertions.Sign(key, id, audience);
        var exchange = await world.SendAsync(label + " exchange", null, HttpMethod.Post, "/v1/agents/token", JsonSerializer.Serialize(new { assertion }));
        if (exchange.Text("token") is not { } token)
        {
            CanaryClasses.Unreachable[CanaryClasses.AgentToken] = $"the exchange route answered {(int)exchange.Status}: {exchange.ErrorCode()}";
            return;
        }

        world.Issued(exchange, CanaryClasses.AgentToken, "exchanged", token);
        await world.SendAsync(label + " claim", null, HttpMethod.Post, "/v1/agents/jobs/claim", "{}",
            request => request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token));
        await world.SendAsync(label + " replayed assertion", null, HttpMethod.Post, "/v1/agents/token", JsonSerializer.Serialize(new { assertion }));
        world.Ledger.Prove(CanaryClasses.AgentToken, "the agent exchanged a signed assertion for a token and presented it to the claim route");
    }

    private static async Task PlantInviteAsync(CanaryWorld world, CanaryActor admin)
    {
        var path = $"/v1/orgs/{admin.OrgId}/memberships";
        var invite = await world.SendAsync("invite create", admin, HttpMethod.Post, path, """{"email":"canary-invitee@example.test"}""");
        var token = invite.Text("invite_token") ?? throw new InvalidOperationException($"invite create answered {(int)invite.Status}: {invite.Body}");
        world.IssuedWithHalf(invite, CanaryClasses.InviteToken, "created", token);
        var id = invite.Text("id");

        await world.SendAsync("invite stage", null, HttpMethod.Post, "/v1/auth/invite-token", JsonSerializer.Serialize(new { invite_token = token }),
            request => request.Headers.TryAddWithoutValidation("Origin", CanaryEnvironment.CustomerOrigin));
        await world.SendAsync("invite stage wrong", null, HttpMethod.Post, "/v1/auth/invite-token",
            JsonSerializer.Serialize(new { invite_token = "evg_invite_" + Guid.NewGuid().ToString("N") }),
            request => request.Headers.TryAddWithoutValidation("Origin", CanaryEnvironment.CustomerOrigin));
        var resend = await world.SendAsync("invite resend", admin, HttpMethod.Post, $"{path}/{id}/resend", "{}");
        var resent = resend.Text("invite_token") ?? throw new InvalidOperationException($"invite resend answered {(int)resend.Status}: {resend.Body}");
        world.IssuedWithHalf(resend, CanaryClasses.InviteToken, "resent", resent);
        await world.SendAsync("invite cancel", admin, HttpMethod.Post, $"{path}/{id}/cancel-invite", "{}");

        // A second invite stays pending to the end, so the scan sees a live digest and a live sealed mail secret.
        var pending = await world.SendAsync("invite create (kept pending)", admin, HttpMethod.Post, path, """{"email":"canary-pending@example.test"}""");
        var kept = pending.Text("invite_token") ?? throw new InvalidOperationException($"second invite create answered {(int)pending.Status}: {pending.Body}");
        world.IssuedWithHalf(pending, CanaryClasses.InviteToken, "pending", kept);
    }

    internal override async Task ProveAsync(CanaryWorld world)
    {
        var digests = await world.CountAsync("select count(*) from public.membership where invite_token_hash is not null and invite_secret_prefix is not null");
        var sealedSecrets = await world.CountAsync("select count(*) from public.invite_mail_secret");
        world.Ledger.Prove(CanaryClasses.InviteToken, digests > 0 && sealedSecrets > 0
            ? $"at scan time {digests} pending invite digest row(s) and {sealedSecrets} sealed invite_mail_secret row(s) exist"
            : $"NOT PLANTED: at scan time {digests} invite digest rows, {sealedSecrets} sealed invite_mail_secret rows");
    }

    private async Task PlantMagicLinkAsync(CanaryWorld world, CanaryActor admin)
    {
        var email = (string)(await world.QueryAsync("select email from public.\"user\" where id = @id", ("id", admin.UserId)))[0][0]!;
        var request = await world.SendAsync("magic link request", null, HttpMethod.Post, "/v1/auth/magic-link/request", JsonSerializer.Serialize(new { email }));
        var message = _magicMail.Messages.Count > 0 ? _magicMail.Messages[^1] : null;
        var cookie = request.SetCookie(MagicCookie);
        if (message is null || cookie is null)
        {
            CanaryClasses.Unreachable[CanaryClasses.MagicLink] = $"the request route answered {(int)request.Status} and the mail seam held {_magicMail.Messages.Count} messages";
            return;
        }

        var marker = message.Link.IndexOf("#t=", StringComparison.Ordinal);
        var token = message.Link[(marker + 3)..];
        world.Register(Canary.Of(CanaryClasses.MagicLink, "token", token));
        world.Register(Canary.Of(CanaryClasses.MagicLink, "link", message.Link));
        world.Register(Canary.Of(CanaryClasses.MagicLink, "browser-cookie", cookie));
        await world.SendAsync("magic link verify wrong", null, HttpMethod.Post, "/v1/auth/magic-link/verify",
            JsonSerializer.Serialize(new { token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }),
            http => http.Headers.TryAddWithoutValidation("Cookie", MagicCookie + "=" + cookie));
        var verify = await world.SendAsync("magic link verify", null, HttpMethod.Post, "/v1/auth/magic-link/verify",
            JsonSerializer.Serialize(new { token }), http => http.Headers.TryAddWithoutValidation("Cookie", MagicCookie + "=" + cookie));
        var session = verify.SetCookie("__Host-evidgate_session") ?? throw new InvalidOperationException($"magic link verify answered {(int)verify.Status} without a session cookie: {verify.Body}");
        world.Register(Canary.Of(CanaryClasses.SessionCookie, "magic-link-session", session));

        await world.SendAsync("magic link verify spent", null, HttpMethod.Post, "/v1/auth/magic-link/verify",
            JsonSerializer.Serialize(new { token }), http => http.Headers.TryAddWithoutValidation("Cookie", MagicCookie + "=" + cookie));
        world.Ledger.Prove(CanaryClasses.MagicLink, await world.CountAsync("select count(*) from public.magic_link_challenge") > 0
            ? "a magic_link_challenge row exists and the mail seam received the one-time link"
            : "NOT PLANTED: no magic_link_challenge row");
    }

    private static async Task PlantSecretRefAsync(CanaryWorld world, CanaryActor admin)
    {
        var value = world.Register(Canary.New(CanaryClasses.SecretRef, "typed-as-reference"));
        var body = JsonSerializer.Serialize(new
        {
            base_urls = new Dictionary<string, string> { ["web"] = "https://staging.example.test" },
            dependency_versions = new Dictionary<string, string> { ["postgres"] = "18.0" },
            secret_refs = new[] { "secret:ok_name", value.Value },
        });
        var refused = await world.SendAsync("secret ref refused", admin, HttpMethod.Post, $"/v1/projects/{admin.ProjectId}/environments/staging/revisions", body);
        var reason = refused.Status == HttpStatusCode.UnprocessableEntity && refused.Body.Contains("secret_value_detected", StringComparison.Ordinal);
        world.Ledger.Prove(CanaryClasses.SecretRef, reason
            ? "the route answered 422 environment_revision_invalid with reason secret_value_detected"
            : $"NOT PLANTED: the route answered {(int)refused.Status}: {refused.ErrorCode()}");
    }

    private sealed class MagicMailCapture : IMagicLinkMail
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<MagicLinkMail> _messages = new();

        internal IReadOnlyList<MagicLinkMail> Messages => [.. _messages];

        public void Post(MagicLinkMail mail) => _messages.Enqueue(mail);
    }
}
