using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// What the healing adapter puts on the wire and where it may send it: the output ceiling it asks the provider to stop at,
/// the single endpoint a request may reach, and the public-host rule on the configured base address.
/// </summary>
public sealed class HealingLlmEgressTests
{
    private static readonly Uri Base = new("https://api.provider.example/inference/go/anthropic/");

    [Fact]
    public async Task The_Reserved_Output_Ceiling_Is_Sent_As_Max_Tokens()
    {
        var handler = new Capture();
        using var client = new HttpClient(handler) { BaseAddress = Base };
        var provider = AnthropicTestSupport.Adapter(client, new HealingLlmOptions { ReservedOutputTokens = 77 });

        var result = await provider.InvokeAsync(AnthropicTestSupport.Request(), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealingLlmStatuses.Ok);
        using var body = JsonDocument.Parse(handler.Body!);
        body.RootElement.GetProperty("max_tokens").GetInt32().ShouldBe(77);
    }

    [Theory]
    [InlineData("https://api.provider.example/inference/go/anthropic/v1/messages", true)]
    [InlineData("https://API.provider.example/inference/go/anthropic/v1/messages", true)]
    [InlineData("https://api.provider.example/v1/messages", false)]
    [InlineData("https://api.provider.example/inference/go/anthropic/v1/messages/batches", false)]
    [InlineData("https://api.provider.example/inference/go/anthropic/v1/models", false)]
    [InlineData("https://api.provider.example/inference/go/anthropic/v1/messages?beta=true", false)]
    [InlineData("https://api.provider.example/inference/go/anthropic/../openai/v1/messages", false)]
    [InlineData("https://evil.example/inference/go/anthropic/v1/messages", false)]
    [InlineData("https://api.provider.example:8443/inference/go/anthropic/v1/messages", false)]
    [InlineData("http://api.provider.example/inference/go/anthropic/v1/messages", false)]
    [InlineData("userinfo", false)]
    public async Task A_Request_Leaves_Only_For_The_Configured_Endpoint(string target, bool allowed)
    {
        // Assembled at run time so the file carries no URL with credentials in it.
        if (target == "userinfo")
        {
            target = "https://" + "caller" + ":" + "secret" + "@api.provider.example/inference/go/anthropic/v1/messages";
        }

        var inner = new Capture();
        var egress = new HealingLlmEgressHandler(new HealingProviderOptions { BaseAddress = Base.ToString() })
        {
            InnerHandler = inner,
        };
        using var invoker = new HttpMessageInvoker(egress);
        using var request = new HttpRequestMessage(HttpMethod.Post, target);

        if (allowed)
        {
            (await invoker.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
            return;
        }

        var failure = await Should.ThrowAsync<InvalidOperationException>(
            () => invoker.SendAsync(request, TestContext.Current.CancellationToken));
        failure.Message.ShouldNotContain("evil");
        inner.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData("https://127.0.0.1/", true)]
    [InlineData("https://169.254.169.254/", true)]
    [InlineData("https://10.1.2.3/", true)]
    [InlineData("https://172.20.0.1/", true)]
    [InlineData("https://192.168.1.1/", true)]
    [InlineData("https://[::1]/", true)]
    [InlineData("https://[fd00::1]/", true)]
    [InlineData("https://localhost/", true)]
    [InlineData("https://db/", true)]
    [InlineData("https://service.internal/", true)]
    [InlineData("https://localhost./", true)]
    [InlineData("https://db./", true)]
    [InlineData("https://x.internal./", true)]
    [InlineData("https://[::ffff:10.0.0.1]/", true)]
    [InlineData("https://[fe80::1]/", true)]
    [InlineData("https://[ff02::1]/", true)]
    [InlineData("https://[2001:db8::1]/", true)]
    [InlineData("https://[2002:0a00:0001::1]/", true)]
    [InlineData("https://2130706433/", true)]
    [InlineData("https://0x7f.1/", true)]
    [InlineData("https://198.18.0.1/", true)]
    [InlineData("https://224.0.0.1/", true)]
    [InlineData("https://api.provider.example./", false)]
    [InlineData("https://[2606:4700::1111]/", false)]
    [InlineData("https://api.provider.example/", false)]
    [InlineData("https://192.0.0.1/", true)]
    [InlineData("https://192.0.2.1/", true)]
    [InlineData("https://198.51.100.1/", true)]
    [InlineData("https://203.0.113.1/", true)]
    [InlineData("https://100.64.0.1/", true)]
    [InlineData("https://0.0.0.0/", true)]
    [InlineData("https://[::]/", true)]
    [InlineData("https://[64:ff9b::808:808]/", true)]
    [InlineData("https://[2002:c000:0201::1]/", true)]
    [InlineData("https://198.51.101.1/", false)]
    [InlineData("https://203.0.114.1/", false)]
    [InlineData("https://192.0.1.1/", false)]
    [InlineData("https://198.17.0.1/", false)]
    [InlineData("https://100.128.0.1/", false)]
    [InlineData("https://[2002:0808:0808::1]/", true)]
    [InlineData("https://[2a00:1450::1]/", false)]
    [InlineData("https://b\u00fccher.example/", false)]
    [InlineData("https://8.8.8.8/", false)]
    public void A_Base_Address_On_The_Platform_Network_Is_Refused_Outside_Development(string address, bool refused)
    {
        var options = new HealingProviderOptions
        {
            Provider = "anthropic",
            BaseAddress = address,
            ApiKeySecret = SecretNames.HealingLlmApiKey,
            GlobalDailyCapMicro = "1000000",
        };

        var production = new HealingProviderOptionsValidator(new Env(Environments.Production)).Validate(null, options);
        var development = new HealingProviderOptionsValidator(new Env(Environments.Development)).Validate(null, options);

        production.Failed.ShouldBe(refused);
        if (refused)
        {
            (production.FailureMessage ?? string.Empty).ShouldContain(HealingProviderKeys.BaseAddress);
        }

        development.Failed.ShouldBeFalse();
    }

    private sealed class Capture : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        internal string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(AnthropicTestSupport.Stream(), System.Text.Encoding.UTF8, "text/event-stream"),
            };
        }
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Evidgate.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
