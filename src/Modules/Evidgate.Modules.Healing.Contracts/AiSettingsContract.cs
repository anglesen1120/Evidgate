namespace Evidgate.Modules.Healing.Contracts;

/// <summary>The names of the platform settings groups that hold the AI configuration staff can change.</summary>
public static class AiSettingsContract
{
    /// <summary>Models and the provider key, published as one revision.</summary>
    public const string Group = "ai";

    /// <summary>The model a deployment that runs the Anthropic provider generates with until it names another.</summary>
    public const string DefaultGenerationModel = "claude-haiku-5-5";

    /// <summary>The model a small input is routed to.</summary>
    public const string SmallModel = "small_model";

    /// <summary>The model a large input is routed to.</summary>
    public const string LargeModel = "large_model";

    /// <summary>The write-only secret slot of the provider's key.</summary>
    public const string ProviderKey = "provider_key";

    /// <summary>The platform-wide daily ceiling, its own group because raising it needs another right.</summary>
    public const string SpendGroup = "ai.spend";

    /// <summary>The ceiling in micro-credit.</summary>
    public const string DailyCapMicro = "daily_cap_micro";
}

/// <summary>A provider key one call was admitted with. It never prints its value.</summary>
public sealed class HealingProviderCredential(string value)
{
    /// <summary>The key.</summary>
    public string Value { get; } = value;

    /// <inheritdoc />
    public override string ToString() => nameof(HealingProviderCredential);
}
