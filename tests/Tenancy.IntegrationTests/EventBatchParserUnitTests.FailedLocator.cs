using Evidgate.Modules.Ingestion.Contracts;
using System.Text;
using Evidgate.Modules.Ingestion.Domain.Events;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class EventBatchParserUnitTests
{
    private const string ValidFailedLocator =
        """{"strategy":"role","value":"button","name":"Save","action":"click","match":"many"}""";

    private const string SchemaFailedLocator =
        """{"schema":"playwright/1","failed_locator":{"rejected":true}}""";

    private static string FailedLocatorEvent(string failedLocatorJson) =>
        Batch(ValidEvent(
            type: "test.finished",
            status: "failed",
            ext: """{"schema":"playwright/1","failed_locator":""" + failedLocatorJson + "}"));

    public static TheoryData<string> InvalidFailedLocatorJson => new()
    {
        """{"strategy":"role","value":"button","extra":1}""",
        """{"strategy":"nope","value":"button"}""",
        """{"strategy":"role","value":"button","action":"fly"}""",
        """{"strategy":"role","value":"button","match":"several"}""",
        """{"strategy":"role","value":"BUTTON"}""",
        """{"strategy":"role","value":"button","name":42}""",
        """{"strategy":"label","value":"Name","name":"n"}""",
        """{"strategy":"role","value":"button","name":""}""",
        """{"strategy":"text","value":""}""",
        """{"value":"button"}""",
        """{"strategy":"role"}""",
        """{"rejected":true}""",
        """{"strategy":"role","value":"button","name":"\u001b[31mSave"}""",
        """{"strategy":"role","value":"button","name":"a\u202Eb"}""",
        """{"strategy":"role","value":"button","name":"a\u061Cb"}""",
        """{"strategy":"role","value":"button","name":"a\u200Eb"}""",
        """{"strategy":"role","value":"button","name":"a\u2066b"}""",
        """{"strategy":"text","value":"a\u007fb"}""",
        """{"strategy":"text","value":"a\u0085b"}""",
    };

    public static TheoryData<string> NonObjectFailedLocatorJson => new()
    {
        "\"not-an-object\"",
        "[]",
        "null",
        "123",
        "true",
    };

    [Fact]
    public void Failed_Locator_Valid_On_Test_Finished_Is_Stored_As_Is()
    {
        var ext = """{"schema":"playwright/1","failed_locator":""" + ValidFailedLocator + "}";
        var result = Parse(Batch(ValidEvent(type: "test.finished", status: "failed", ext: ext)));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldBe(ext);
    }

    [Fact]
    public void Failed_Locator_On_Test_Started_Is_Dropped_As_Unknown()
    {
        var ext = """{"schema":"playwright/1","failed_locator":""" + ValidFailedLocator + "}";
        var result = Parse(Batch(ValidEvent(type: "test.started", ext: ext)));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldBe(SchemaExt);
    }

    [Fact]
    public void Failed_Locator_Absent_Leaves_Other_Keys_Unchanged()
    {
        const string ext = """{"schema":"playwright/1","title":"saved"}""";
        var result = Parse(Batch(ValidEvent(type: "test.finished", status: "failed", ext: ext)));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldBe(ext);
        result.Events[0].PayloadJson.ShouldNotContain("failed_locator");
    }

    [Fact]
    public void Unknown_Ext_Key_Is_Still_Dropped_Beside_Failed_Locator()
    {
        var ext =
            """{"schema":"playwright/1","evil":"x","failed_locator":"""
            + ValidFailedLocator
            + "}";
        var result = Parse(Batch(ValidEvent(type: "test.finished", status: "failed", ext: ext)));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldNotContain("evil");
        result.Events[0].PayloadJson.ShouldContain(ValidFailedLocator);
    }

    [Theory]
    [MemberData(nameof(InvalidFailedLocatorJson))]
    [MemberData(nameof(NonObjectFailedLocatorJson))]
    public void Invalid_Failed_Locator_Becomes_Marker(string failedLocatorJson)
    {
        var result = Parse(FailedLocatorEvent(failedLocatorJson));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldBe(SchemaFailedLocator);
    }

    [Fact]
    public void Megabyte_Failed_Locator_Value_Becomes_Marker()
    {
        var huge = new string('z', 1_048_576);
        var result = Parse(FailedLocatorEvent(
            """{"strategy":"text","value":""" + "\"" + huge + "\"}"));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldBe(SchemaFailedLocator);
    }

    [Fact]
    public void Over_Cap_Value_And_Name_Become_Marker_While_Exact_Caps_Are_Kept()
    {
        var valueOver = new string('z', FailedLocator.ValueMaxLength + 1);
        var nameOver = new string('q', FailedLocator.NameMaxLength + 1);
        Parse(FailedLocatorEvent("""{"strategy":"text","value":""" + "\"" + valueOver + "\"}"))
            .Events[0].PayloadJson.ShouldBe(SchemaFailedLocator);
        Parse(FailedLocatorEvent(
                """{"strategy":"role","value":"button","name":""" + "\"" + nameOver + "\"}"))
            .Events[0].PayloadJson.ShouldBe(SchemaFailedLocator);

        var valueAt = new string('z', FailedLocator.ValueMaxLength);
        var nameAt = new string('q', FailedLocator.NameMaxLength);
        var kept = Parse(FailedLocatorEvent(
            """{"strategy":"role","value":"button","name":""" + "\"" + nameAt + "\"}"));
        kept.IsAccepted.ShouldBeTrue();
        kept.Events[0].PayloadJson.ShouldContain(nameAt);

        var valueKept = Parse(FailedLocatorEvent(
            """{"strategy":"text","value":""" + "\"" + valueAt + "\"}"));
        valueKept.IsAccepted.ShouldBeTrue();
        valueKept.Events[0].PayloadJson.ShouldContain(valueAt);
    }

    [Fact]
    public void Nul_In_Failed_Locator_Is_Refused_Upstream()
    {
        var result = Parse(FailedLocatorEvent(
            """{"strategy":"text","value":"a\u0000b"}"""));

        result.IsAccepted.ShouldBeFalse();
        result.Events.ShouldBeEmpty();
        result.Errors[0].Reason.ShouldBe("invalid_value");
    }

    [Fact]
    public void Lone_Surrogate_In_Failed_Locator_Is_Refused_Upstream()
    {
        var result = Parse(FailedLocatorEvent(
            """{"strategy":"text","value":"a\uD800b"}"""));

        result.IsAccepted.ShouldBeFalse();
        result.Events.ShouldBeEmpty();
        result.Errors[0].Reason.ShouldBe("invalid_value");
    }

    [Fact]
    public void Failed_Locator_Over_Cap_Falls_Back_To_Marker_At_The_Byte_Boundary()
    {
        var filler = new string('z', 8109);
        var ext =
            """{"schema":"playwright/1","location":{"file":""" + "\"" + filler
            + "\"},\"failed_locator\":{\"strategy\":\"role\",\"value\":\"button\"}}";
        var result = Parse(Batch(ValidEvent(type: "test.finished", status: "failed", ext: ext)));

        result.IsAccepted.ShouldBeTrue();
        Encoding.UTF8.GetByteCount(result.Events[0].PayloadJson)
            .ShouldBe(EventExtAllowList.MaxResidueBytes);
        result.Events[0].PayloadJson.ShouldEndWith(
            ",\"failed_locator\":{\"rejected\":true}}");
    }

    [Fact]
    public void Failed_Locator_Is_Omitted_When_Even_The_Marker_Overruns_The_Cap()
    {
        var filler = new string('z', 8132);
        var ext =
            """{"schema":"playwright/1","location":{"file":""" + "\"" + filler
            + "\"},\"failed_locator\":{\"strategy\":\"role\",\"value\":\"button\"}}";
        var result = Parse(Batch(ValidEvent(type: "test.finished", status: "failed", ext: ext)));

        result.IsAccepted.ShouldBeTrue();
        result.Events[0].PayloadJson.ShouldNotContain("failed_locator");
        Encoding.UTF8.GetByteCount(result.Events[0].PayloadJson).ShouldBe(8180);
    }

    [Fact]
    public void Other_Residue_Over_The_Cap_Is_Still_Refused_With_Failed_Locator_Present()
    {
        var filler = new string('z', 8200);
        var ext =
            """{"schema":"playwright/1","location":{"file":""" + "\"" + filler
            + "\"},\"failed_locator\":{\"strategy\":\"role\",\"value\":\"button\"}}";
        var result = Parse(Batch(ValidEvent(type: "test.finished", status: "failed", ext: ext)));

        result.IsAccepted.ShouldBeFalse();
        result.Errors[0].Reason.ShouldBe("ext_too_large");
    }

    [Fact]
    public void Failed_Locator_Actions_Match_Reporter_And_Mapping_Doc()
    {
        const string docMarker = "Closed action/matcher list (same order everywhere):";
        var root = RlsExceptionFile.RepositoryRoot;
        var docLines = File.ReadAllLines(
            Path.Combine(root, "contracts", "adapter", "playwright-mapping.md"));
        var markerIndex = Array.FindIndex(
            docLines,
            line => line.Contains(docMarker, StringComparison.Ordinal));
        Assert.True(markerIndex >= 0, "mapping doc marker missing");

        var docActions = new List<string>();
        var inFence = false;
        for (var i = markerIndex + 1; i < docLines.Length; i++)
        {
            var line = docLines[i].Trim();
            if (!inFence)
            {
                if (line == "```")
                {
                    inFence = true;
                }

                continue;
            }

            if (line == "```")
            {
                break;
            }

            if (line.Length > 0)
            {
                docActions.Add(line);
            }
        }

        var reporterActions = File.ReadAllLines(
                Path.Combine(root, "packages", "adapter-playwright", "src", "failedLocatorActions.ts"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 2
                && line[0] == '\''
                && line.EndsWith("',", StringComparison.Ordinal))
            .Select(line => line[1..^2])
            .ToArray();

        Assert.True(docActions.Count > 0);
        Assert.True(reporterActions.Length > 0);
        FailedLocator.Actions.ShouldBe(reporterActions);
        reporterActions.ShouldBe(docActions.ToArray());
    }
}
