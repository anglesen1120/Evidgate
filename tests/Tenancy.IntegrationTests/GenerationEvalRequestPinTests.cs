using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What the provider receives for the checklist and test case fixtures, held to the requests the build before the
/// result text actions sent. The lock records prompts, schemas and seeds; this covers how the records around them are
/// put together. A deliberate change of that assembly records the new digest here, with a new evaluation.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class GenerationEvalRequestPinTests(PostgresTenancyFixture database)
{
    private const string Expected = "sha256:fe0455c3b029ff2868aac35e8a656024a558c13bdbaaa8a053151129b6d800a3";

    [Fact]
    public async Task DraftActionRequests_AreUnchanged()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var requests = new StringBuilder();
        foreach (var fixture in GenerationEvalFiles.Requirements().Concat(GenerationEvalFiles.Roles()))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var run = await world.RunAsync(fixture);
            run.Sent.ShouldNotBeEmpty(fixture.Id);
            requests.Append(fixture.Id).Append('\n');
            foreach (var payload in run.Sent)
            {
                // Ids and digests are new in every run, and rows seeded in one millisecond may be read in either
                // order: the lines are compared as a set with duplicates, everything else is fixed by the fixture.
                requests.AppendJoin('\n', Volatile().Replace(payload, "?").Split('\n').Order(StringComparer.Ordinal))
                    .Append('\n');
            }
        }

        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(requests.ToString())));

        digest.ShouldBe(Expected, requests.ToString());
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|sha256:[0-9a-f]{64}", RegexOptions.None, 1000)]
    private static partial Regex Volatile();
}
