using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Notifications;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <c>POST /v1/webhooks/email-provider</c> over the real Api host and a real database: the signed bounce and
/// complaint suppress one address, every refusal leaves the table untouched, a replay changes nothing, and the
/// app role can neither read the table nor lift a suppression.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationWebhookTests(PostgresTenancyFixture fixture)
{
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string Pepper = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    private static readonly string PermanentBounce = Bounce("Permanent", "bounce@example.test");
    private static readonly string TemporaryBounce = Bounce("Temporary", "later@example.test");
    private static readonly string Complaint = Event("email.complained", "complaint@example.test");

    private sealed record World(TenancyApiFactory Api, HttpClient Client, DedicatedDatabase Database) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync().ConfigureAwait(false);
            await Database.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<World> StartAsync(string? webhookSecret = Secret, string? pepper = Pepper) =>
        await fixture.StartDedicatedAsync(async database =>
        {
            // The test host's environment secret provider reads the same configuration keys the defaults would.
            var configuration = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (webhookSecret is not null)
            {
                configuration[SecretNames.ToConfigurationKey(SecretNames.ResendWebhookSecret)] = webhookSecret;
            }

            if (pepper is not null)
            {
                configuration[SecretNames.ToConfigurationKey(SecretNames.NotificationSuppressionPepper)] = pepper;
            }

            var api = TenancyApiFactory.RealResolver(fixture.AppConnectionString(database), configuration);
            return new World(api, api.CreateClient(), database);
        }).ConfigureAwait(false);

    [Fact]
    public async Task PermanentBounce_Signed_SuppressesAndRecordsOneRow()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), PermanentBounce);

        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        (await CountAsync(world)).ShouldBe(1);
        (await fixture.ScalarAsync<string>(world.Database, "select reason from public.email_suppression"))
            .ShouldBe("bounce");
    }

    [Fact]
    public async Task Complaint_Signed_SuppressesAndRecordsOneRow()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), Complaint);

        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        (await CountAsync(world)).ShouldBe(1);
        (await fixture.ScalarAsync<string>(world.Database, "select reason from public.email_suppression"))
            .ShouldBe("complaint");
    }

    [Fact]
    public async Task TemporaryBounce_Signed_StoresNothing()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), TemporaryBounce);

        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task DeliveredEvent_Signed_StoresNothing()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), Event("email.delivered", "delivered@example.test"));

        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task BadSignature_Refused401_ChangesNothing()
    {
        await using var world = await StartAsync();
        var id = NewId();
        var timestamp = NowSeconds();
        using var response = await PostAsync(
            world, id, PermanentBounce, timestamp, "v1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

        await AssertRefusedAsync(response, 401);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task MissingSignatureHeader_Refused401_ChangesNothing()
    {
        await using var world = await StartAsync();
        using var request = Request(NewId(), PermanentBounce);
        request.Headers.Remove("svix-signature");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertRefusedAsync(response, 401);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task MissingIdHeader_Refused401_ChangesNothing()
    {
        await using var world = await StartAsync();
        using var request = Request(NewId(), PermanentBounce);
        request.Headers.Remove("svix-id");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertRefusedAsync(response, 401);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task OldTimestamp_Refused401_ChangesNothing()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), PermanentBounce, NowSeconds() - 600);

        await AssertRefusedAsync(response, 401);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task FutureTimestamp_Refused401_ChangesNothing()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), PermanentBounce, NowSeconds() + 600);

        await AssertRefusedAsync(response, 401);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task ChangedBody_Refused401_ChangesNothing()
    {
        await using var world = await StartAsync();
        var id = NewId();
        var timestamp = NowSeconds();
        var signature = Sign(id, timestamp, PermanentBounce);
        using var response = await PostAsync(world, id, TemporaryBounce, timestamp, signature);

        await AssertRefusedAsync(response, 401);
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task SameEventTwice_ReplayChangesNothing()
    {
        await using var world = await StartAsync();
        var id = NewId();

        using var first = await PostAsync(world, id, PermanentBounce);
        using var replay = await PostAsync(world, id, PermanentBounce);

        first.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        replay.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        (await CountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task SameEventTwice_WithADifferentBody_Is409()
    {
        await using var world = await StartAsync();
        var id = NewId();

        using var first = await PostAsync(world, id, PermanentBounce);
        using var conflict = await PostAsync(world, id, Complaint);

        first.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        await AssertCodeAsync(conflict, 409, "idempotency_conflict");
        (await CountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task TwoParallelDeliveries_OfOneEvent_LeaveOneRow()
    {
        await using var world = await StartAsync();
        var id = NewId();

        var responses = await Task.WhenAll(
            PostAsync(world, id, PermanentBounce, NowSeconds()),
            PostAsync(world, id, PermanentBounce, NowSeconds()));
        foreach (var response in responses)
        {
            using (response)
            {
                response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
            }
        }

        (await CountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task SignedUnparsableBody_Is422_ChangesNothing()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), "{not json");

        await AssertCodeAsync(response, 422, "request_invalid");
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task SignedBodyWithALoneSurrogate_Is422_ChangesNothing()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), """{"type":"\ud800"}""");

        await AssertCodeAsync(response, 422, "request_invalid");
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task SignedComplaint_StopsTheNextSend_WithNoProviderCall()
    {
        await using var world = await StartAsync();
        using var response = await PostAsync(world, NewId(), Complaint);
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);

        await using var mail = NotificationTestWorld.Start(
            fixture, world.Database.Name, emailEnabled: true, linkSource: new FakeNotificationLinkSource());
        var org = await mail.SeedOrganizationAsync();
        var id = await mail.EnqueueAndGetIdAsync(
            org, NotificationSendTests.QuotaRequest("quota:after-complaint", "complaint@example.test"));

        await mail.RunSendAsync(org, id);

        (await mail.ReadAsync(id))!.State.ShouldBe("suppressed");
        mail.Sender.Sends.ShouldBeEmpty();
    }

    [Fact]
    public async Task WebhookSecretUnset_Is503_EvenForASignedBody()
    {
        await using var world = await StartAsync(webhookSecret: null);
        using var response = await PostAsync(world, NewId(), PermanentBounce);

        await AssertCodeAsync(response, 503, "unavailable");
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task SuppressionPepperUnset_Is503()
    {
        await using var world = await StartAsync(pepper: null);
        using var response = await PostAsync(world, NewId(), PermanentBounce);

        await AssertCodeAsync(response, 503, "unavailable");
        (await CountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task AppRole_CannotReadSuppressionRows_Directly()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();

        var refused = await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var connection = new NpgsqlConnection(fixture.AppConnectionString(database));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "select count(*) from public.email_suppression";
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        });

        refused.SqlState.ShouldBe("42501");
    }

    [Fact]
    public async Task AppRole_CannotLiftASuppression()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var hash = await SeedSuppressionAsync(database);

        var refused = await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var connection = new NpgsqlConnection(fixture.AppConnectionString(database));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "select evidgate.email_suppression_lift(@hash, @actor)";
            command.Parameters.AddWithValue("hash", hash);
            command.Parameters.AddWithValue("actor", Guid.CreateVersion7());
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        });

        refused.SqlState.ShouldBe("42501");
        (await fixture.ScalarAsync<long>(database, "select count(*) from public.email_suppression")).ShouldBe(1);
    }

    [Fact]
    public async Task Owner_LiftsASuppression_DeletesTheRowAndWritesOneAuditRow()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var hash = await SeedSuppressionAsync(database);
        var actor = Guid.CreateVersion7();

        await using (var connection = new NpgsqlConnection(fixture.OwnerConnectionString(database)))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "select evidgate.email_suppression_lift(@hash, @actor)";
            command.Parameters.AddWithValue("hash", hash);
            command.Parameters.AddWithValue("actor", actor);
            (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)).ShouldBe(true);
        }

        (await fixture.ScalarAsync<long>(database, "select count(*) from public.email_suppression")).ShouldBe(0);
        (await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.platform_operator_audit where action = 'email.suppression.lifted' and actor = '{actor}'"))
            .ShouldBe(1);
    }

    private async Task<byte[]> SeedSuppressionAsync(DedicatedDatabase database)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("seed-" + database.Name));
        var payload = SHA256.HashData(Encoding.UTF8.GetBytes("payload-" + database.Name));

        await using var connection = new NpgsqlConnection(fixture.AppConnectionString(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select evidgate_resolve.email_suppression_record(@hash, 'bounce', @event_id, @payload)";
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.AddWithValue("event_id", "evt_seed_" + database.Name);
        command.Parameters.AddWithValue("payload", payload);
        (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)).ShouldBe("recorded");
        return hash;
    }

    private static HttpRequestMessage Request(string id, string body, long? timestamp = null)
    {
        var ts = timestamp ?? NowSeconds();
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/webhooks/email-provider")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("svix-id", id);
        request.Headers.Add("svix-timestamp", ts.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("svix-signature", Sign(id, ts, body));
        return request;
    }

    private static async Task<HttpResponseMessage> PostAsync(
        World world, string id, string body, long? timestamp = null, string? signature = null)
    {
        var request = Request(id, body, timestamp);
        if (signature is not null)
        {
            request.Headers.Remove("svix-signature");
            request.Headers.Add("svix-signature", signature);
        }

        return await world.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static string Sign(string id, long timestamp, string body)
    {
        var key = NotificationSecretFormats.WebhookKey(Secret)!;
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{id}.{timestamp}.")));
        hmac.AppendData(Encoding.UTF8.GetBytes(body));
        return "v1," + Convert.ToBase64String(hmac.GetHashAndReset());
    }

    private static long NowSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static string NewId() => "msg_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    private static string Bounce(string type, string address) =>
        "{\"type\":\"email.bounced\",\"data\":{\"to\":[\""
        + address
        + "\"],\"bounce\":{\"type\":\""
        + type
        + "\"}}}";

    private static string Event(string type, string address) =>
        "{\"type\":\"" + type + "\",\"data\":{\"to\":[\"" + address + "\"]}}";

    private async Task<long> CountAsync(World world) =>
        await fixture.ScalarAsync<long>(world.Database, "select count(*) from public.email_suppression");

    private static async Task AssertRefusedAsync(HttpResponseMessage response, int status) =>
        await AssertCodeAsync(response, status, "webhook_signature_invalid");

    private static async Task AssertCodeAsync(HttpResponseMessage response, int status, string code)
    {
        response.StatusCode.ShouldBe((System.Net.HttpStatusCode)status);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        document.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe(code);
    }
}
