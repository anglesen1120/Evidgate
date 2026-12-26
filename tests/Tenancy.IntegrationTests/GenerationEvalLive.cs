using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The evaluation against a real provider. Off unless switched on, never used by the gate, and refused unless the
/// operator states the key, the prices and a spending limit the worst case stays under. The key is read from the
/// environment only.
/// </summary>
internal sealed record GenerationEvalLive(
    string BaseAddress,
    string ApiKey,
    string Model,
    decimal MaxCostUsd,
    decimal InputUsdPerMillion,
    decimal OutputUsdPerMillion)
{
    internal const string Prefix = "EVIDGATE_GENERATION_EVAL_";

    private static readonly string[] Required =
        ["BASEADDRESS", "APIKEY", "MODEL", "MAX_COST_USD", "INPUT_USD_PER_MTOK", "OUTPUT_USD_PER_MTOK"];

    internal string Provider => new Uri(BaseAddress).Host;

    /// <summary>Neither value nor refusal when live mode is off.</summary>
    internal static (GenerationEvalLive? Live, string? Refusal) Read(Func<string, string?> environment)
    {
        if (environment(Prefix + "LIVE") != "1")
        {
            return (null, null);
        }

        var missing = Required
            .Select(name => Prefix + name)
            .Where(name => string.IsNullOrWhiteSpace(environment(name)))
            .ToList();
        if (missing.Count > 0)
        {
            return (null, "live evaluation refused, not set: " + string.Join(", ", missing));
        }

        var live = new GenerationEvalLive(
            environment(Prefix + "BASEADDRESS")!,
            environment(Prefix + "APIKEY")!,
            environment(Prefix + "MODEL")!,
            Money(environment(Prefix + "MAX_COST_USD")!),
            Money(environment(Prefix + "INPUT_USD_PER_MTOK")!),
            Money(environment(Prefix + "OUTPUT_USD_PER_MTOK")!));
        return (live, null);
    }

    /// <summary>The estimate to print and, above the limit, the reason not to start.</summary>
    internal (string Estimate, string? Refusal) Price(long inputTokens, long outputTokens)
    {
        var usd = ((inputTokens * InputUsdPerMillion) + (outputTokens * OutputUsdPerMillion)) / 1_000_000m;
        var estimate = string.Create(
            CultureInfo.InvariantCulture,
            $"live evaluation worst case: {inputTokens} input and {outputTokens} output tokens, {usd:0.00} USD (limit {MaxCostUsd:0.00} USD)");
        return (estimate, usd > MaxCostUsd ? "live evaluation refused: the worst case is above the limit" : null);
    }

    internal void Configure(IServiceCollection services)
    {
        services.PostConfigure<HealingProviderOptions>(options =>
        {
            options.Kind = HealingProviderKind.Anthropic;
            options.BaseAddress = BaseAddress;
            options.ApiKeySecret = SecretNames.HealingLlmApiKey;
            options.GlobalDailyCapMicro = long.MaxValue.ToString(CultureInfo.InvariantCulture);
        });
        services.AddSingleton<ISecretProvider>(new KeyOnly(ApiKey));
    }

    private static decimal Money(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private sealed class KeyOnly(string key) : ISecretProvider
    {
        public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(name == SecretNames.HealingLlmApiKey ? key : Environment.GetEnvironmentVariable(name));
    }
}
