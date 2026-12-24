using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Fingerprint <c>fp1</c> against its shared vector file: the fixed values, the changes that keep one break together,
/// the changes that keep two breaks apart, and hostile input.
/// </summary>
public sealed class IncidentFingerprintTests
{
    private static readonly JsonDocument Corpus = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(RlsExceptionFile.RepositoryRoot, "fixtures", "incident-fingerprint", "v1.json")));

    private static readonly Guid Case = Guid.Parse("0197a1b2-0000-7000-8000-00000000000a");

    [Fact]
    public void Vectors_GiveTheirFixedValues()
    {
        Corpus.RootElement.GetProperty("version").GetString().ShouldBe("fp1");
        var vectors = Rows("vectors");
        vectors.Length.ShouldBeGreaterThanOrEqualTo(17);
        foreach (var vector in vectors)
        {
            var name = vector.GetProperty("name").GetString();
            var computed = IncidentFingerprintRegistry.Default.Compute(Input(vector.GetProperty("input")));
            computed.Version.ShouldBe("fp1", name);
            computed.Value.ShouldBe(vector.GetProperty("fingerprint").GetString(), name);

            // The canonical document in the file is what was hashed, checked without the production hasher.
            if (vector.GetProperty("canonical").GetString() is { } canonical)
            {
                computed.Value.ShouldBe(
                    "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))), name);
            }
        }
    }

    [Fact]
    public void SameBreak_HasOneFingerprint()
    {
        var pairs = Rows("same");
        pairs.Length.ShouldBeGreaterThanOrEqualTo(30);
        var split = pairs
            .Where(pair => Fingerprint(pair, "a") != Fingerprint(pair, "b") || Fingerprint(pair, "a") is null)
            .Select(pair => pair.GetProperty("name").GetString())
            .ToArray();
        split.ShouldBeEmpty();
    }

    [Fact]
    public void DifferentBreaks_HaveDifferentFingerprints()
    {
        var pairs = Rows("different");
        pairs.Length.ShouldBeGreaterThanOrEqualTo(20);
        var joined = pairs
            .Where(pair => Fingerprint(pair, "a") == Fingerprint(pair, "b"))
            .Select(pair => pair.GetProperty("name").GetString())
            .ToArray();
        joined.ShouldBeEmpty();
    }

    /// <summary>
    /// The accepted collision: a translated accessible name must not split a break, so two elements that differ only in
    /// that name share a fingerprint and a reader has to compare the stored name.
    /// </summary>
    [Fact]
    public void KnownCollision_TwoRoleLocatorsThatDifferOnlyInName()
    {
        var save = Value(Role("button", "Save"));
        save.ShouldNotBeNull();
        Value(Role("button", "Delete")).ShouldBe(save);
        Value(Role("button", "L\u01b0u")).ShouldBe(save);
        Value(Role("button", null)).ShouldNotBe(save);
        Value(Role("link", "Save")).ShouldNotBe(save);
    }

    [Fact]
    public void NewVersion_GivesAnotherValue_AndLeavesTheOldAlgorithmAlone()
    {
        var input = Css("#save");
        var next = new IncidentFingerprintRegistry(
            "fp2",
            new Dictionary<string, Func<IncidentFingerprintInput, string?>>(StringComparer.Ordinal)
            {
                ["fp1"] = IncidentFingerprintV1.Compute,
                ["fp2"] = row => "sha256:" + new string('2', 64),
            });

        var current = IncidentFingerprintRegistry.Default.Compute(input);
        var changed = next.Compute(input);

        changed.Version.ShouldBe("fp2");
        changed.Value.ShouldNotBe(current.Value);
        IncidentFingerprintRegistry.Default.Compute(input).ShouldBe(current);
    }

    [Fact]
    public void NothingToGoOn_HasAVersionAndNoValue()
    {
        var empty = new IncidentFingerprintInput(Case, "other", null, null, null, null, null);
        var computed = IncidentFingerprintRegistry.Default.Compute(empty);
        computed.Version.ShouldBe("fp1");
        computed.Value.ShouldBeNull();

        Value(empty with { ErrorText = "Error: boom" }).ShouldNotBeNull();
        Value(empty with { ErrorClass = "timeout" }).ShouldNotBeNull();
        Value(empty with { LocatorStrategy = "css", OldLocator = "#save" }).ShouldNotBeNull();
    }

    [Fact]
    public void HostileValues_AreHashedInBoundedTime()
    {
        string[] pieces =
        [
            "[", "]", "(", ")", "\"", "'", "\\", "0", "1234567890", "[data-x=\"", ">>", "//*[@id='", "deadbeef1",
            "\ud83d\ude00", "\u202e", "\u200f", ":r", "\u00ab", "_r_", "css=", " ", "-", "#", ".", "=",
        ];
        var random = new Random(792);
        var values = pieces.Select(piece => Repeat(() => piece, 512))
            .Concat(Enumerable.Range(0, 200).Select(_ => Repeat(() => pieces[random.Next(pieces.Length)], 512)))
            .ToArray();

        var clock = Stopwatch.StartNew();
        foreach (var value in values)
        {
            foreach (var strategy in new[] { "role", "label", "testid", "text", "css", "xpath", "other" })
            {
                Value(new IncidentFingerprintInput(
                        Case, "locator_not_found", strategy, value, value, "click", "Error: " + value))
                    .ShouldNotBeNull();
            }

            // A first line of white space alone identifies nothing.
            var lineOnly = Value(new IncidentFingerprintInput(Case, "other", null, null, null, null, value + "\n" + value));
            (lineOnly is null).ShouldBe(string.IsNullOrWhiteSpace(value));
        }

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void LongValues_AreHashedInLinearTime()
    {
        // Quadratic work on values this long takes minutes; one pass takes milliseconds.
        string[] pieces = ["[", "[a=\"1\"]", "#1", "\\3", "\\31 ", ">>", "(", "\"", "'", "1.", ":r", "_r_", "a ", "//"];
        var clock = Stopwatch.StartNew();
        foreach (var piece in pieces)
        {
            var value = Repeat(() => piece, 400_000);
            foreach (var strategy in new[] { "css", "xpath", "testid" })
            {
                Value(new IncidentFingerprintInput(
                        Case, "other", strategy, value, null, "click", "Error: " + value))
                    .ShouldNotBeNull();
            }
        }

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void DynamicParts_HexRun_IsReplacedOnlyAtEightCharacters()
    {
        IncidentDynamicParts.Replace("abcdef1").ShouldBe("abcdef{n}");
        IncidentDynamicParts.Replace("abcdef12").ShouldBe("{n}");
        IncidentDynamicParts.Replace("abcdefab").ShouldBe("abcdefab");
    }

    [Fact]
    public void DynamicParts_GeneratedId_AcceptsASixteenCharacterSuffixOnly()
    {
        IncidentDynamicParts.Replace(":r" + new string('g', 15) + "1:").ShouldBe("{n}");
        IncidentDynamicParts.Replace(":r" + new string('g', 16) + "1:")
            .ShouldBe(":r" + new string('g', 16) + "{n}:");
    }

    [Fact]
    public void SelectorText_HostileHexEscapes_NormaliseWithoutThrowing()
    {
        (string Input, string Expected)[] cases =
        [
            ("#\\31", "#{n}"),
            ("#\\", "#\\"),
            (".\\110000 ", ".\\{n} "),
            ("#\\0 ", "#\\{n} "),
            ("#a\\31", "#a{n}"),
            ("[a=\\", "[a=\\"),
        ];
        foreach (var (input, expected) in cases)
        {
            IncidentSelectorText.Css(input).ShouldBe(expected, input);
            Value(Css(input)).ShouldNotBeNull(input);
        }
    }

    private static string Repeat(Func<string> next, int length)
    {
        var text = new StringBuilder(length + 16);
        while (text.Length < length)
        {
            text.Append(next());
        }

        return text.ToString();
    }

    private static JsonElement[] Rows(string name) => [.. Corpus.RootElement.GetProperty(name).EnumerateArray()];

    private static string? Fingerprint(JsonElement pair, string side) => Value(Input(pair.GetProperty(side)));

    private static string? Value(IncidentFingerprintInput input) =>
        IncidentFingerprintRegistry.Default.Compute(input).Value;

    private static IncidentFingerprintInput Role(string role, string? name) =>
        new(Case, "locator_not_found", "role", role, name, "click", "Error: locator.click: nothing matched");

    private static IncidentFingerprintInput Css(string selector) =>
        new(Case, "locator_not_found", "css", selector, null, "click", "Error: locator.click: nothing matched");

    private static IncidentFingerprintInput Input(JsonElement input)
    {
        string? Text(string member) => input.GetProperty(member).GetString();
        return new IncidentFingerprintInput(
            input.GetProperty("case_id").GetGuid(),
            Text("error_class")!,
            Text("locator_strategy"),
            Text("old_locator"),
            Text("old_locator_name"),
            Text("locator_action"),
            Text("error_text"));
    }
}
