using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The evaluation against a real provider. Off unless switched on, never used by the gate, and refused unless the
/// operator states the key, the models, their prices and a spending limit the worst case stays under. The key is read
/// from the environment only.
/// </summary>
internal sealed record GenerationEvalLive(
    string BaseAddress,
    string ApiKey,
    IReadOnlyList<string> Models,
    decimal MaxCostUsd,
    string? Catalog = null,
    string? KeyHeader = null,
    string? SessionHeader = null,
    IReadOnlyList<string>? Fixtures = null,
    decimal VndPerUsd = GenerationEvalLive.DefaultVndPerUsd)
{
    internal const string Prefix = "EVIDGATE_GENERATION_EVAL_";

    internal const decimal DefaultVndPerUsd = 26_100m;

    // One attempt and the one schema repair.
    private const int Attempts = 2;

    // The schema, the role profile and the wrapping around the fixture's own text.
    private const int FramingBytes = 8_000;

    private static readonly string[] Required = ["BASEADDRESS", "APIKEY", "MODELS", "MAX_COST_USD"];

    internal string Provider => new Uri(BaseAddress).IdnHost.ToLowerInvariant();

    /// <summary>Test only: the transport that reaches a local stub instead of the named host.</summary>
    internal Func<HttpMessageHandler>? Transport { get; init; }

    /// <summary>Test only: told what was seeded before each run, so a stub can answer it.</summary>
    internal Action<EvalScenario>? Seeded { get; init; }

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
            return Refused("not set: " + string.Join(", ", missing));
        }

        if (!TryMoney(environment(Prefix + "MAX_COST_USD"), out var limit))
        {
            return Refused(Prefix + "MAX_COST_USD must be a positive number");
        }

        var rate = DefaultVndPerUsd;
        if (environment(Prefix + "VND_PER_USD") is { } stated && !TryMoney(stated, out rate))
        {
            return Refused(Prefix + "VND_PER_USD must be a positive number");
        }

        var catalog = environment(Prefix + "CATALOG_FILE") is { Length: > 0 } path ? File.ReadAllText(path) : null;
        var live = new GenerationEvalLive(
            environment(Prefix + "BASEADDRESS")!,
            environment(Prefix + "APIKEY")!,
            List(environment(Prefix + "MODELS"))!,
            limit,
            catalog,
            environment(Prefix + "KEYHEADER"),
            environment(Prefix + "SESSIONHEADER"),
            List(environment(Prefix + "FIXTURES")),
            rate);
        var unpriced = live.Models.Where(model => live.SpecOf(model) is null).ToList();
        return unpriced.Count == 0
            ? (live, null)
            : Refused(
                "no price for " + string.Join(", ", unpriced) + "; add it to the file " + Prefix
                + "CATALOG_FILE names (without that file only the built-in models are priced)");

        static (GenerationEvalLive?, string?) Refused(string reason) => (null, "live evaluation refused, " + reason);

        static IReadOnlyList<string>? List(string? value) =>
            string.IsNullOrWhiteSpace(value)
                ? null
                : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal AiModelSpec? SpecOf(string model) =>
        new AiModelCatalog(
                Options.Create(new AiModelCatalogOptions { Catalog = Catalog, CatalogVersion = "live" }),
                Options.Create(new HealingProviderOptions { Kind = HealingProviderKind.Anthropic }))
            .SpecOf(model);

    /// <summary>The fixtures the run takes: all of them, or the named subset in the named order.</summary>
    internal IReadOnlyList<EvalFixture> Select(IReadOnlyList<EvalFixture> all) =>
        Fixtures is null ? all : [.. Fixtures.Select(id => all.Single(fixture => fixture.Id == id))];

    /// <summary>The worst case to print and, above the limit, the reason not to start.</summary>
    internal (string Estimate, string? Refusal) Price(IReadOnlyList<EvalFixture> fixtures)
    {
        var limits = new GenerationOutputLimits();
        var micro = 0m;
        foreach (var model in Models)
        {
            var spec = SpecOf(model)!;
            foreach (var fixture in fixtures)
            {
                var action = GenerationActionSpec.For(fixture.OutputKind, fixture.OutputKind)!;
                var bytes = Encoding.UTF8.GetByteCount(action.Instructions)
                    + Encoding.UTF8.GetByteCount(fixture.InputText) + FramingBytes;
                micro += Attempts * spec.WorstCaseMicro(bytes, Math.Min(limits.For(action), spec.MaxOutputTokens));
            }
        }

        var usd = micro / 1_000_000m;
        var estimate = string.Create(
            CultureInfo.InvariantCulture,
            $"live evaluation worst case: {fixtures.Count} fixtures x {Models.Count} models, {usd:0.00} USD (limit {MaxCostUsd:0.00} USD)");
        return (estimate, usd > MaxCostUsd ? "live evaluation refused: the worst case is above the limit" : null);
    }

    internal void Configure(IServiceCollection services, GenerationEvalMeter meter)
    {
        services.PostConfigure<HealingProviderOptions>(options =>
        {
            options.Kind = HealingProviderKind.Anthropic;
            options.BaseAddress = BaseAddress;
            options.ApiKeySecret = SecretNames.HealingLlmApiKey;
            options.KeyHeader = KeyHeader;
            options.SessionHeader = SessionHeader;
            // The gateway itself refuses to spend past the limit.
            options.GlobalDailyCapMicro = decimal.ToInt64(MaxCostUsd * 1_000_000m).ToString(CultureInfo.InvariantCulture);
        });
        if (Catalog is not null)
        {
            services.PostConfigure<AiModelCatalogOptions>(options =>
            {
                options.Catalog = Catalog;
                options.CatalogVersion = "live";
            });
        }

        services.AddSingleton<ISecretProvider>(provider =>
            new KeyFirst(ApiKey, provider.GetRequiredService<IConfiguration>()));
        if (Transport is { } transport)
        {
            services.AddHttpClient<AnthropicMessagesProvider>().ConfigurePrimaryHttpMessageHandler(transport);
        }

        services.AddTransient<IHealingLlmProvider>(provider =>
            new MeteredProvider(provider.GetRequiredService<AnthropicMessagesProvider>(), meter));
    }

    private static bool TryMoney(string? value, out decimal money) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out money) && money > 0;

    // The provider key from the environment; every other secret where the host would have found it.
    private sealed class KeyFirst(string key, IConfiguration configuration) : ISecretProvider
    {
        public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(
                name == SecretNames.HealingLlmApiKey ? key : configuration[SecretNames.ToConfigurationKey(name)]);
    }

    private sealed class MeteredProvider(IHealingAdmittedProvider inner, GenerationEvalMeter meter)
        : IHealingAdmittedProvider
    {
        public Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken) =>
            InvokeAsync(request, new HealingProviderCall(Credential: null, MaxOutputTokens: null), cancellationToken);

        public async Task<HealingLlmResult> InvokeAsync(
            HealingLlmRequest request, HealingProviderCall admitted, CancellationToken cancellationToken)
        {
            var started = Stopwatch.GetTimestamp();
            var result = await inner.InvokeAsync(request, admitted, cancellationToken);
            meter.Add(new EvalCall(result, Stopwatch.GetElapsedTime(started)));
            return result;
        }
    }
}

/// <summary>One answered call of a live run.</summary>
internal sealed record EvalCall(HealingLlmResult Result, TimeSpan Elapsed);

/// <summary>The calls since the last read.</summary>
internal sealed class GenerationEvalMeter
{
    private readonly ConcurrentQueue<EvalCall> _calls = new();

    internal void Add(EvalCall call) => _calls.Enqueue(call);

    internal IReadOnlyList<EvalCall> Take()
    {
        var taken = new List<EvalCall>(_calls.Count);
        while (_calls.TryDequeue(out var call))
        {
            taken.Add(call);
        }

        return taken;
    }
}
