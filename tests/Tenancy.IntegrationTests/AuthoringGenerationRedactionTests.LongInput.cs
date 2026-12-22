using System.Text;
using System.Text.Json.Nodes;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Redaction over a whole long input and over the serialized settings document: a secret is found wherever it sits
/// in a text over 40k characters, nothing is cut before redaction, and a phone value stays readable in the prompt
/// JSON so the phone rule masks it.
/// </summary>
public sealed partial class AuthoringGenerationRedactionTests
{
    [Fact]
    public async Task InvokeAsync_LongInput_SecretsAcrossWindowBoundariesAreMaskedAndTextIsWhole()
    {
        var password = string.Concat("long", "Passw0rd!");
        var apiKey = string.Concat("sk-", "projAbCdEfGhIjKlMnOpQrStUvWx");
        var email = string.Concat("boundary.person", "@", "example.test");
        var tail = "TAIL-SENTINEL-9f2c the requirement continues to the end";

        // Each secret straddles a large offset: the password value crosses 32768, the API key 65536 and the mail 98304.
        var builder = new StringBuilder();
        builder.Append('a', 32754).Append('\n');
        builder.Append("password=").Append(password).Append('\n');
        builder.Append('b', 65526 - builder.Length - 1).Append('\n');
        builder.Append(apiKey).Append('\n');
        builder.Append('c', 98296 - builder.Length - 1).Append('\n');
        builder.Append(email).Append('\n').Append(tail);
        var input = builder.ToString();
        input.Length.ShouldBeGreaterThan(40_000);

        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, input));

        reply.Status.ShouldBe(HealingLlmStatuses.Ok);
        spy.Calls.ShouldBe(1);
        var sent = spy.Payloads.ShouldHaveSingleItem();
        sent.ShouldContain(tail, Case.Sensitive);
        sent.ShouldContain("[redacted:", Case.Sensitive);
        foreach (var secret in new[] { password, apiKey, email })
        {
            ContainsBytes(sent, secret).ShouldBeFalse("a secret across a window boundary must not reach the provider");
        }
    }

    [Fact]
    public async Task InvokeAsync_ValuesInSettingsPromptText_AreMaskedWithoutBlockingTheCall()
    {
        var phone = "+84 912 345 678";
        var typed = string.Concat("hunt", "er2");
        var settings = JsonNode.Parse(
            $$"""{"priority_criteria":{"critical":"Call {{phone}} to confirm payment","high":"<input name=\"pwd\" value=\"{{typed}}\">","medium":"","low":""} }""");
        var serialized = GenerationEnvelopeBuilder.PromptText(settings!);
        serialized.ShouldContain(phone);
        serialized.ShouldContain($"value=\"{typed}\"");

        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, serialized));

        reply.Status.ShouldBe(HealingLlmStatuses.Ok);
        spy.Calls.ShouldBe(1);
        var sent = spy.Payloads.ShouldHaveSingleItem();
        ContainsBytes(sent, phone).ShouldBeFalse("a phone value in the settings record must be masked");
        ContainsBytes(sent, typed).ShouldBeFalse("a quoted input value in the settings record must be masked");
        sent.ShouldContain("[redacted:", Case.Sensitive);
        sent.ShouldContain("confirm payment", Case.Sensitive);
    }
}
