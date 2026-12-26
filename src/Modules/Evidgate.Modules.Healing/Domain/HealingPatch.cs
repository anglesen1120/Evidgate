using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// One locator as <c>contracts/healing/healing-patch.v1.json</c> names it: a role locator has a role and a name, every
/// other strategy a value. The texts are untrusted, so <see cref="ToString"/> prints the strategy only.
/// </summary>
internal sealed record PatchLocator(string Strategy, string? Role, string? Name, string? Value, bool Exact)
{
    /// <inheritdoc />
    public override string ToString() => Strategy;

    /// <summary>The contract's object; an absent member is left out, never written as null.</summary>
    internal JsonObject ToJson()
    {
        var node = new JsonObject { ["strategy"] = Strategy, ["exact"] = Exact };
        if (Role is not null)
        {
            node["role"] = Role;
        }

        if (Name is not null)
        {
            node["name"] = Name;
        }

        if (Value is not null)
        {
            node["value"] = Value;
        }

        return node;
    }
}

/// <summary>The change of one locator in one step of an approved script revision, and nothing else.</summary>
internal sealed record HealingPatch(
    Guid BaseScriptRevision,
    string BaseContentHash,
    int StepNo,
    PatchLocator OldLocator,
    PatchLocator NewLocator)
{
    /// <summary>The bytes of the stored patch file: the RFC 8785 form of the contract document.</summary>
    internal byte[] ToCanonicalUtf8() => JsonCanonicalizer.CanonicalizeUtf8(ToJson());

    /// <summary>
    /// The digest a later approval binds to: the patch, the base revision, the incident context it was made from and
    /// the rules that made it.
    /// </summary>
    internal string CandidateHash(string contextHash, string ruleVersion) =>
        CanonicalHash.FromCanonical(JsonCanonicalizer.CanonicalizeUtf8(new JsonObject
        {
            ["patch"] = ToJson(),
            ["base_script_revision"] = BaseScriptRevision.ToString("D"),
            ["base_content_hash"] = BaseContentHash,
            ["context_hash"] = contextHash,
            ["rule_version"] = ruleVersion,
        }));

    private JsonObject ToJson() => new()
    {
        ["schema_version"] = 1,
        ["base_script_revision"] = BaseScriptRevision.ToString("D"),
        ["base_content_hash"] = BaseContentHash,
        ["step_no"] = StepNo,
        ["old_locator"] = OldLocator.ToJson(),
        ["new_locator"] = NewLocator.ToJson(),
    };
}
