using System.Security.Cryptography;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Operators;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The API host of one database with the operator console configured and one staff member signed in. Sign-in is the
/// production session opener; the Google round trip in front of it belongs to Identity.IntegrationTests.
/// </summary>
internal sealed class OperatorReevaluationHost : IAsyncDisposable
{
    private const string Origin = "https://operator.evidgate.test";

    private readonly TenancyApiFactory _api;
    private readonly HttpClient _client;
    private readonly IReadOnlyDictionary<string, string> _cookies;

    private OperatorReevaluationHost(
        TenancyApiFactory api, HttpClient client, IReadOnlyDictionary<string, string> cookies, Guid operatorId) =>
        (_api, _client, _cookies, OperatorId) = (api, client, cookies, operatorId);

    internal Guid OperatorId { get; }

    internal static async Task<OperatorReevaluationHost> StartAsync(PostgresTenancyFixture fixture, string database)
    {
        var subject = "reevaluation-" + Guid.CreateVersion7().ToString("N");
        var operatorId = await fixture.ScalarAsync<Guid>(
            database,
            "insert into public.platform_operator (issuer, subject, state) "
            + $"values ('{GoogleEndpoints.Issuer}', '{subject}', 'enabled') returning id");
        var api = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Operator:Origin"] = Origin,
                ["EVIDGATE:Operator:ClientId"] = "operator-reevaluation.apps.googleusercontent.com",
                ["EVIDGATE:Operator:HostedDomain"] = "evidgate-staff.test",
                ["EVIDGATE:OPERATOR:CLIENTSECRET"] = "operator-reevaluation-secret",
                ["EVIDGATE:OPERATOR:CONNECTIONSTRING"] = fixture.OperatorAuthConnectionString(database),
                ["EVIDGATE:SESSION:PEPPER"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            });
        var client = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(Origin),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        return new OperatorReevaluationHost(api, client, await SignInAsync(api, subject), operatorId);
    }

    /// <summary>The signed-in operator asks for one run's evaluation, the body spelled as the request carries it.</summary>
    internal Task<ApiAnswer> AskAsync(Guid org, Guid run, string json = "{}") =>
        _client.SendRawAsync(
            HttpMethod.Post,
            $"/internal/operator/orgs/{org:D}/runs/{run:D}/evaluations",
            headers =>
            {
                headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
                headers.Add("Origin", Origin);
                headers.Add("X-XSRF-TOKEN", _cookies["XSRF-TOKEN"]);
            },
            json);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _api.DisposeAsync();
    }

    private static async Task<IReadOnlyDictionary<string, string>> SignInAsync(TenancyApiFactory api, string subject)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Scheme = Uri.UriSchemeHttps;
        context.Request.Host = new HostString(new Uri(Origin).Host);

        var opened = await scope.ServiceProvider.GetRequiredService<OperatorSessions>()
            .OpenAsync(context, GoogleEndpoints.Issuer, subject, TestContext.Current.CancellationToken);
        opened.Outcome.ShouldBe(OperatorSignInOutcome.Opened);

        return context.Response.Headers.SetCookie
            .Select(value => value!.Split(';', 2)[0].Split('=', 2))
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
    }
}
