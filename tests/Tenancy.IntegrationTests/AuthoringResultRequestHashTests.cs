using Evidgate.Modules.Authoring.Application.Generation;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The idempotency digest of a start request: a stored key replays only while the digest of the same request stays
/// what it was, so a member added for another action may change it only when it is sent.
/// </summary>
public sealed class AuthoringResultRequestHashTests
{
    // SHA-256 of the canonical JSON of the request below, computed outside this code base.
    private const string ChecklistDigest = "sha256:d7e32ebc125170cc6d3cebddc9cc09a1a32e208b517dfdcf7e7186042faf2b40";

    [Fact]
    public void RequestHash_ChecklistRequest_IsUnchangedByTheResultMembers() =>
        StartGenerationCommandHandler.RequestHash(Checklist()).ShouldBe(ChecklistDigest);

    [Fact]
    public void RequestHash_EachResultMember_ChangesTheDigest()
    {
        var id = Guid.Parse("0198f000-0000-7000-8000-000000000004");
        var other = Guid.Parse("0198f000-0000-7000-8000-000000000005");

        string[] digests =
        [
            ChecklistDigest,
            StartGenerationCommandHandler.RequestHash(Checklist() with { ReleaseId = id }),
            StartGenerationCommandHandler.RequestHash(Checklist() with { ReleaseId = other }),
            StartGenerationCommandHandler.RequestHash(Checklist() with { RunId = id }),
            StartGenerationCommandHandler.RequestHash(Checklist() with { RunId = id, EvidenceRevision = 1 }),
            StartGenerationCommandHandler.RequestHash(Checklist() with { RunId = id, EvidenceRevision = 2 }),
        ];

        digests.ShouldBeUnique();
    }

    private static StartGenerationCommand Checklist() => new(
        Guid.Parse("0198f000-0000-7000-8000-000000000000"),
        "checklist",
        Guid.Parse("0198f000-0000-7000-8000-000000000001"),
        Guid.Parse("0198f000-0000-7000-8000-000000000002"),
        Guid.Parse("0198f000-0000-7000-8000-000000000003"),
        1,
        "focus on totals",
        "key-1",
        "seed");
}
