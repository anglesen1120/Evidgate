using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Contract.Tests;

/// <summary>
/// The wire shape of <c>POST /v1/artifacts/upload-url</c>: the optional, raise-only <c>sensitivity</c> request
/// member and the stored <c>sensitivity</c> the answer carries, which a client reads before it sends bytes.
/// </summary>
public sealed class EvidenceUploadUrlContractTests
{
    private const string Path = "/artifacts/upload-url";

    private static readonly string[] RequestFields =
    [
        "run_id", "producer_id", "execution_key", "attempt_no", "kind", "media_type", "bytes", "sha256",
        "sensitivity",
    ];

    private static readonly string[] RequiredRequestFields =
    [
        "run_id", "producer_id", "execution_key", "attempt_no", "kind", "media_type", "bytes", "sha256",
    ];

    private static readonly string[] ResponseFields =
    [
        "artifact_id", "object_key", "upload_url", "required_headers", "expires_at", "sensitivity",
    ];

    /// <summary>The request's <c>sensitivity</c> is optional and accepts only <c>sensitive</c>.</summary>
    [Fact]
    public void Request_Schema_Declares_OptionalRaiseOnlySensitivity()
    {
        var schema = OpenApiSpec.Load().Operation(Path, "post")["requestBody"]!["content"]!["application/json"]!["schema"]!
            .AsObject();

        Sorted(Properties(schema)).ShouldBe(Sorted(RequestFields));
        Sorted(Required(schema)).ShouldBe(Sorted(RequiredRequestFields));

        var sensitivity = schema["properties"]!["sensitivity"]!.AsObject();
        sensitivity["type"]!.GetValue<string>().ShouldBe("string");
        sensitivity["enum"]!.AsArray().Select(value => value!.GetValue<string>()).ShouldBe(["sensitive"]);
    }

    /// <summary>The response requires the stored <c>sensitivity</c>, one of the two persisted values.</summary>
    [Fact]
    public void Response_Schema_Requires_TheStoredSensitivity()
    {
        var schema = OpenApiSpec.Load().Schema("UploadUrlResponse");

        Sorted(Properties(schema)).ShouldBe(Sorted(ResponseFields));
        Sorted(Required(schema)).ShouldBe(Sorted(ResponseFields));

        var sensitivity = schema["properties"]!["sensitivity"]!.AsObject();
        sensitivity["type"]!.GetValue<string>().ShouldBe("string");
        sensitivity["enum"]!.AsArray().Select(value => value!.GetValue<string>()).ShouldBe(["normal", "sensitive"]);
    }

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];

    private static string[] Properties(JsonObject schema) =>
        [.. schema["properties"]!.AsObject().Select(member => member.Key)];

    private static string[] Required(JsonObject schema) =>
        [.. schema["required"]!.AsArray().Select(member => member!.GetValue<string>())];
}
