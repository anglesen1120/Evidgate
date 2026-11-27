using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.LinearTestSupport;

namespace Tenancy.IntegrationTests;

public sealed class TrackerLinearImportRegistrationTests
{
    [Fact]
    public async Task RegisteredClient_DisablesRedirectsAndCookies_AndPinsTheGuardedChain()
    {
        var host = Host(Fixture("issues-mixed.json"));
        var inspected = false;
        var services = new ServiceCollection();
        services.AddLinearImportClient();
        services.Configure<HttpClientFactoryOptions>(nameof(LinearImportSource), options =>
            options.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                using var transport = builder.PrimaryHandler.ShouldBeOfType<SocketsHttpHandler>();
                transport.AllowAutoRedirect.ShouldBeFalse();
                transport.UseCookies.ShouldBeFalse();
                builder.AdditionalHandlers.ShouldContain(item => item is TrackerOutboundAllowlistHandler);
                inspected = true;
                builder.PrimaryHandler = host;
            }));
        using var provider = services.BuildServiceProvider();

        var teams = await provider.GetRequiredService<LinearImportSource>()
            .ListResourcesAsync(Token, TestContext.Current.CancellationToken);

        inspected.ShouldBeTrue();
        teams.ShouldNotBeNull().Count.ShouldBe(1);
        host.Requests.Single().Uri.ShouldBe(new Uri("https://api.linear.app/graphql"));
    }

    [Fact]
    public async Task RegisteredClient_ForeignHost_IsRefusedBeforeAnythingIsSent()
    {
        var host = Host(Fixture("issues-mixed.json"));
        var services = new ServiceCollection();
        services.AddLinearImportClient();
        services.Configure<HttpClientFactoryOptions>(nameof(LinearImportSource), options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = host));
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(LinearImportSource));
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token);

        await Should.ThrowAsync<InvalidOperationException>(
            () => client.PostAsync("https://evil.test/graphql", new StringContent("{}"), TestContext.Current.CancellationToken));
        host.Requests.ShouldBeEmpty();

        // Positive control: the same client reaches the pinned host.
        using var response = await client.PostAsync(
            "https://api.linear.app/graphql", new StringContent("{\"query\":\"query Teams { x }\"}"), TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        host.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public void Source_ReportsTheLinearProvider()
    {
        Source(Host(Fixture("issues-mixed.json"))).Provider.ShouldBe(TrackerProvider.Linear);
    }
}
