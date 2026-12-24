using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// <c>GET /v1/auth/providers</c> over the real mail sender: a mail settings group that cannot be read refuses
/// every send, so the mail link is not offered even though the deployment holds a key.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MailSettingsProvidersSignalTests(DatabaseFixture fixture)
{
    // Only the mail group's read fails; the sign-in groups keep answering, so the providers stay listed.
    private const string BreakMailGroupReads = """
        alter function evidgate.platform_setting_effective(text) rename to platform_setting_effective_intact;
        create function evidgate.platform_setting_effective(p_group text)
        returns table (
          revision_id uuid, seq bigint, schema_version integer, new_values jsonb, first_values jsonb,
          created_at timestamptz)
        language plpgsql security definer set search_path = '' as $$
        begin
          if p_group = 'mail.provider' then
            raise exception 'injected mail settings read failure';
          end if;
          return query select * from evidgate.platform_setting_effective_intact(p_group);
        end $$;
        grant execute on function evidgate.platform_setting_effective(text) to evidgate_app;
        """;

    private const string RestoreMailGroupReads = """
        drop function evidgate.platform_setting_effective(text);
        alter function evidgate.platform_setting_effective_intact(text) rename to platform_setting_effective;
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unreadable_mail_settings_hide_the_mail_link_despite_a_deployment_key()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        var handler = new MailProviderStubHandler();
        var mail = MailSettings.HostConfig(handler, extra: new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Login:PublicBaseUrl"] = "https://app.evidgate.test",
            ["EVIDGATE:MAGICLINK:PEPPER"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["EVIDGATE:MagicLink:PepperVersion"] = "1",
        });
        var host = rig.NewHost(extra: mail.Extra, configure: mail.Services);

        // Broken before the host starts, so this process never holds a mail settings revision.
        await host.ExecuteSuperuserSqlAsync(BreakMailGroupReads);
        var client = rig.CustomerClient(host);

        var unreadable = await ListAsync(client);
        unreadable.Providers.ShouldBe(["google", "entra"]);
        unreadable.MagicLink.ShouldBeFalse("every send is refused while the mail settings cannot be read");
        using (var request = await client.PostAsJsonAsync(
            "/v1/auth/magic-link/request", new { email = "member@evidgate.test" }, Token))
        {
            request.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        await host.ExecuteSuperuserSqlAsync(RestoreMailGroupReads);

        (await ListAsync(client)).MagicLink.ShouldBeTrue("the read was the only missing piece");
        handler.Calls.ShouldBeEmpty();
    }

    private static async Task<(string[] Providers, bool MagicLink)> ListAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/v1/auth/providers", Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Token);

        return (
            [.. json.GetProperty("providers").EnumerateArray().Select(item => item.GetString()!)],
            json.GetProperty("magic_link").GetBoolean());
    }
}
