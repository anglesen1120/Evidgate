using System.Text;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The job document's pure layer with no database: the schema key, strict serialisation and canonical hash,
/// member-order and escape independence, and every closed refusal reason the server rules produce.
/// </summary>
public sealed class JobSpecRulesUnitTests
{
    private static readonly ContractSchemaSet Schemas =
        ContractSchemaSet.Load(Path.Combine(RlsExceptionFile.RepositoryRoot, "contracts"));

    private static readonly Guid RunId = Guid.Parse("018f0000-0000-7000-8000-000000000001");

    private static readonly Guid SuiteRevision = Guid.Parse("018f0000-0000-7000-8000-000000000002");

    private static readonly Guid EnvironmentRevision = Guid.Parse("018f0000-0000-7000-8000-000000000003");

    private static readonly Guid OtherId = Guid.Parse("018f0000-0000-7000-8000-000000000004");

    private static JobSpec Sample() => JobSpecSamples.Valid(RunId, SuiteRevision, EnvironmentRevision);

    [Fact]
    public void ValidDocument_ValidatesAgainstTheSchema_AndDeserialisesStrictly()
    {
        var spec = Sample();
        var canonical = JobSpecCodec.Canonicalize(spec);

        Schemas.Validate(JobSpecCodec.SchemaKey, canonical).IsValid.ShouldBeTrue();

        var hash = JobSpecCodec.Hash(canonical);
        hash.ShouldStartWith("sha256:");
        hash.Length.ShouldBe(71);

        var parsed = JobSpecCodec.Deserialize(canonical);
        parsed.ShouldNotBeNull();
        Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(parsed)).ShouldBe(Encoding.UTF8.GetString(canonical));
    }

    [Fact]
    public void CanonicalHash_IsIndependentOfMemberOrderAndJsonEscapes()
    {
        var spec = Sample();
        var canonical = JobSpecCodec.Canonicalize(spec);
        var hash = JobSpecCodec.Hash(canonical);
        var text = Encoding.UTF8.GetString(canonical);

        var reordered = ReverseMembers(JsonNode.Parse(text)!).ToJsonString();
        reordered.ShouldNotBe(text);
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(reordered)).ShouldBe(hash);

        var vietnamese = spec with
        {
            Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["người_dùng/đăng_nhập.spec.ts"]))],
        };
        var literal = Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(vietnamese));
        var escaped = string.Concat(literal.Select(character => character > 0x7f ? $"\\u{(int)character:x4}" : character.ToString()));
        escaped.ShouldContain("\\u1edd");
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(escaped))
            .ShouldBe(JobSpecCodec.Hash(JobSpecCodec.Canonicalize(vietnamese)));
    }

    [Fact]
    public void OptionalNullMembers_NormaliseToTheSameRecordAndHash()
    {
        var canonical = JobSpecCodec.Canonicalize(Sample());
        var node = JsonNode.Parse(Encoding.UTF8.GetString(canonical))!.AsObject();
        node["limits"]!.AsObject()["cpu_ms"] = null;
        node["prepare"]![0]!.AsObject()["params"]!.AsObject()["directory"] = null;

        var parsed = JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(node.ToJsonString()));

        parsed.ShouldNotBeNull();
        Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(parsed)).ShouldBe(Encoding.UTF8.GetString(canonical));
    }

    [Fact]
    public void StrictDeserialisation_RefusesUnknownMissingNullAndWrongTypedMembers()
    {
        var text = Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(Sample()));

        JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(Mutate(text, root => root["extra"] = 1))).ShouldBeNull();
        JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(Mutate(text, root => root.Remove("run_namespace")))).ShouldBeNull();
        JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(Mutate(text, root => root["run_namespace"] = null))).ShouldBeNull();
        JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(Mutate(text, root => root["queue_timeout_s"] = "300"))).ShouldBeNull();
        JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(Mutate(text, root => root["engine"]!.AsObject()["extra"] = true))).ShouldBeNull();
        JobSpecCodec.Deserialize(Encoding.UTF8.GetBytes(Mutate(text, root => root["limits"]!.AsObject().Remove("memory_mb")))).ShouldBeNull();
    }

    [Fact]
    public void InvalidDocuments_ProduceSchemaPathsAndClosedReasons()
    {
        var sample = Sample();
        var cases = new (JobSpec Spec, string Path)[]
        {
            (sample with { Engine = new JobSpecEngine("playwright", "latest", JobSpecSamples.EngineDigest) }, "/engine/version"),
            (sample with { Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["tests/a.spec.ts;id"]))] }, "/execute/0/params/*/0"), // the shared mapper masks names under params
            (sample with { ArtifactPolicy = sample.ArtifactPolicy with { DefaultSensitivity = "secret" } }, "/artifact_policy/default_sensitivity"),
        };

        foreach (var (spec, path) in cases)
        {
            var verdict = Schemas.Validate(JobSpecCodec.SchemaKey, JobSpecCodec.Canonicalize(spec));
            verdict.IsValid.ShouldBeFalse();

            var details = JobSpecRules.SchemaDetails(verdict);
            details.ShouldContain(candidate => candidate.Path == path);
            details.First(candidate => candidate.Path == path).Reason.ShouldNotBeNullOrEmpty();
        }
    }

    [Fact]
    public void NamespaceRule_RefusesOnlyAMismatchedNamespace()
    {
        var detail = JobSpecRules.NamespaceDetails(RunId, JobSpec.NamespaceOf(OtherId));

        JobSpecRules.NamespaceDetails(RunId, JobSpec.NamespaceOf(RunId)).ShouldBeNull();
        detail.ShouldNotBeNull();
        detail!.Path.ShouldBe("/run_namespace");
        detail.Reason.ShouldBe(JobSpecRules.RunNamespaceMismatch);
    }

    [Fact]
    public void PinnedRules_RefuseMismatchedRevisionsRefsCommitAndDigest()
    {
        var spec = Sample() with { SecretRefs = ["secret:API_TOKEN"] };
        var facts = new JobSpecRunFacts(
            SuiteRevision,
            EnvironmentRevision,
            ["secret:API_TOKEN", "secret:DB_PASSWORD"],
            JobSpecSamples.Commit.ToUpperInvariant(),
            new Dictionary<string, string> { ["api"] = JobSpecSamples.AppDigest, ["web"] = "pending" });

        JobSpecRules.PinnedDetails(spec, facts).ShouldBeEmpty();
        JobSpecRules.PinnedDetails(spec with { SuiteRevisionId = OtherId }, facts)
            .ShouldContain(detail => detail.Path == "/suite_revision_id" && detail.Reason == JobSpecRules.SuiteRevisionMismatch);
        JobSpecRules.PinnedDetails(spec with { EnvironmentRevisionId = OtherId }, facts)
            .ShouldContain(detail => detail.Path == "/environment_revision_id" && detail.Reason == JobSpecRules.EnvironmentRevisionMismatch);
        JobSpecRules.PinnedDetails(spec with { SecretRefs = ["secret:ONLY_PROD"] }, facts)
            .ShouldContain(detail => detail.Path == "/secret_refs/0" && detail.Reason == JobSpecRules.SecretRefUndeclared);
        JobSpecRules.PinnedDetails(spec with { SecretRefs = ["secret:API_TOKEN", "secret:API_TOKEN"] }, facts)
            .ShouldContain(detail => detail.Path == "/secret_refs/1" && detail.Reason == JobSpecRules.SecretRefDuplicate);
        JobSpecRules.PinnedDetails(spec with { Commit = JobSpecSamples.OtherCommit }, facts)
            .ShouldContain(detail => detail.Path == "/commit" && detail.Reason == JobSpecRules.CommitMismatch);
        JobSpecRules.PinnedDetails(spec with { AppDigest = JobSpecSamples.OtherDigest }, facts)
            .ShouldContain(detail => detail.Path == "/app_digest" && detail.Reason == JobSpecRules.AppDigestMismatch);

        var noDigests = facts with { Components = new Dictionary<string, string> { ["api"] = "pending" } };
        JobSpecRules.PinnedDetails(spec with { AppDigest = JobSpecSamples.OtherDigest }, noDigests).ShouldBeEmpty();
        JobSpecRules.PinnedDetails(spec with { Commit = JobSpecSamples.OtherCommit }, facts with { TestCommit = null }).ShouldBeEmpty();
    }

    [Fact]
    public void SecretDetails_NameEveryFreeTextFieldAndNeverEchoTheValue()
    {
        var spec = Sample();
        var cases = new (JobSpec Spec, string Path)[]
        {
            (spec with { Repo = "https://github.com/acme/" + JobSpecSamples.SecretValue }, "/repo"),
            (spec with { Prepare = [new JobSpecStep<InstallDependenciesParams>("install_dependencies", new InstallDependenciesParams("workspace/" + JobSpecSamples.SecretValue))] }, "/prepare/0/params/directory"),
            (spec with { Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["tests/" + JobSpecSamples.SecretValue + ".ts"]))] }, "/execute/0/params/selectors/0"),
            (spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = ["results/" + JobSpecSamples.SecretValue + "/out.png"] } }, "/artifact_policy/allow_paths/0"),
            (spec with { SecretRefs = ["secret:" + JobSpecSamples.SecretValue] }, "/secret_refs/0"),
            (spec with { Engine = spec.Engine with { Family = "sk-a1b2c3d4e5f6g7h8" } }, "/engine/family"),
            (spec with { Engine = spec.Engine with { Version = "1.0.0+" + JobSpecSamples.SecretValue } }, "/engine/version"),
        };

        foreach (var (candidate, path) in cases)
        {
            var details = JobSpecRules.SecretDetails(candidate);
            var detail = details.ShouldHaveSingleItem();
            var error = JobSpecRules.Invalid(details);

            detail.Path.ShouldBe(path);
            detail.Reason.ShouldBe(JobSpecRules.SecretValueDetected);
            error.Code.ShouldBe(JobSpecRules.InvalidCode);
            error.Status.ShouldBe(422);
            (error.Message + " " + string.Join(" ", details.Select(row => row.Path + " " + row.Reason)))
                .ShouldNotContain(JobSpecSamples.SecretValue);
        }

        var invalidUrl = JobSpecRules.SecretDetails(spec with { Repo = "not-a-url" }).ShouldHaveSingleItem();
        invalidUrl.Path.ShouldBe("/repo");
        invalidUrl.Reason.ShouldBe(UrlSafety.InvalidUrl);
    }

    [Theory]
    [InlineData("tests/@gh" + "p_16C7e42F292c6912E7710c838347Ae178B4a.spec.ts")]
    [InlineData("tests/~gh" + "p_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData("tests/run-gh" + "p_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData("tests/agh" + "p_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData("tests/4f9d2c7a1be84d05a6c3f1029bd7e8a4c5f6a1b2.spec.ts")]
    [InlineData("results/q7Zk2Lm9Xc4Vb8Nn3Qw6Er1Ty5Ui0Op2As")]
    [InlineData("results/q7Zk2Lm9Xc4Vb8Nn-3Qw6Er1Ty5Ui0Op2As")]
    [InlineData("results/MFRGGZDFMZTWQ2LKNNWG23TPOBYXE43U")]
    [InlineData("results/KRSXG5CTMVRXEZLUKNSWG4TFOQ")]
    [InlineData("results/k3j9x2mq8vbn4tzr7wp1cy6hdf5lsg0a")]
    [InlineData("results/x-ey" + "JhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig")]
    [InlineData("results/eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9/out.png")]
    public void SecretInsideAPathIsRefused(string path)
    {
        var spec = Sample();

        var details = JobSpecRules.SecretDetails(spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = [path] } });

        details.ShouldHaveSingleItem().Reason.ShouldBe(JobSpecRules.SecretValueDetected);
    }

    [Theory]
    [InlineData("tests/login-with-2fa-and-backup-code.spec.ts")]
    [InlineData("tests/checkout-with-saved-card-3ds2-challenge.spec.ts:12:4")]
    [InlineData("tests/US-1234-user-can-reset-password.spec.ts")]
    [InlineData("tests/auth/access_token.spec.ts")]
    [InlineData("tests/auth/client_secret_rotation.spec.ts")]
    [InlineData("tests/run-sk-navigation-tests.spec.ts")]
    [InlineData("tests/i18n/sk-translations.spec.ts")]
    [InlineData("tests/sk-navigation-tests.spec.ts")]
    [InlineData("tests/npm_install_flow.spec.ts")]
    [InlineData("tests/pypi-publishing.spec.ts")]
    [InlineData("tests/checkout-sk-locale-step2.spec.ts")]
    [InlineData("tests/i18n-sk-checkout-v2.spec.ts")]
    [InlineData("results/run-3f2a9c1e-7b4d-4c3a-9e21-5d6f7a8b9c0d")]
    [InlineData("results/3f2a9c1e-7b4d-4c3a-9e21-5d6f7a8b9c0d-trace.zip")]
    [InlineData("results/playwright-report-20261224T101500Z")]
    [InlineData("screens/iPhone13ProMax-checkout-flow.png")]
    [InlineData("tests/PROJ1234-TC5678-login-step2.spec.ts")]
    [InlineData("tests/USER_REGISTRATION_AND_BILLING_FLOW_V2.spec.ts")]
    [InlineData("results/build-a1b2c3d4e5f6-chromium-linux")]
    [InlineData("src/test/java/OAuth2AuthorizationCodeFlowIntegrationTest.java")]
    [InlineData("src/test/java/Iso8601DateFormattingRoundTripTest.java")]
    [InlineData("playwright-report-chromium-1280x720")]
    [InlineData("results/018f0000-0000-7000-8000-000000000012")]
    public void OrdinaryLongNamesAreAccepted(string path)
    {
        var spec = Sample();

        JobSpecRules.SecretDetails(spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = [path] } }).ShouldBeEmpty();
    }

    [Fact]
    public void RepositoryAddresses_AreJudgedRunByRun()
    {
        var spec = Sample();

        JobSpecRules.SecretDetails(spec with { Repo = "https://github.com/acme/checkout-web-e2e-tests-v2.git" }).ShouldBeEmpty();
        JobSpecRules.SecretDetails(spec with { Repo = "https://git.example.com/acme/4f9d2c7a1be84d05a6c3f1029bd7e8a4c5f6a1b2.git" })
            .ShouldHaveSingleItem().Path.ShouldBe("/repo");
        JobSpecRules.SecretDetails(spec with { Repo = "https://github.com/acme/~gh" + "p_16C7e42F292c6912E7710c838347Ae178B4a" })
            .ShouldHaveSingleItem().Path.ShouldBe("/repo");
        JobSpecRules.SecretDetails(spec with { Repo = "https://git.example.com/acme/q7Zk2Lm9Xc4Vb8Nn_3Qw6Er1Ty5Ui0Op2As" })
            .ShouldHaveSingleItem().Path.ShouldBe("/repo");
        JobSpecRules.SecretDetails(spec with { Repo = "https://git.example.com/acme/token%20hunter2secretvalue" })
            .ShouldHaveSingleItem().Path.ShouldBe("/repo");
        JobSpecRules.SecretDetails(spec with { Repo = "https://github.com/acme/sk-learn-examples" }).ShouldBeEmpty();
        JobSpecRules.SecretDetails(spec with { Repo = "https://github.com/acme/client_secret_rotation" }).ShouldBeEmpty();
        // Assembled here: a token body with two digit groups otherwise reads as words.
        var token = "npm_" + "abcdefghijkl12mnopqrstuvwx34yzabcdef";
        JobSpecRules.SecretDetails(spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = ["results/" + token] } })
            .ShouldHaveSingleItem().Path.ShouldBe("/artifact_policy/allow_paths/0");
        JobSpecRules.SecretDetails(spec with { Repo = "https://git.example.com:99999/acme/checkout" })
            .ShouldHaveSingleItem().Reason.ShouldBe(UrlSafety.InvalidUrl);
    }

    [Fact]
    public void ErrorFactories_CarryTheClosedCodesAndStatuses()
    {
        var failure = JobSpecRules.SerialisationFailure;
        failure.Path.ShouldBeEmpty();
        failure.Reason.ShouldBe(JobSpecRules.NotSerialisable);

        JobSpecRules.Invalid([failure]).Status.ShouldBe(422);
        JobSpecRules.RunConflict.Code.ShouldBe(JobSpecRules.RunConflictCode);
        JobSpecRules.RunConflict.Status.ShouldBe(409);
        JobSpecRules.Corrupt.Code.ShouldBe(JobSpecRules.CorruptCode);
        JobSpecRules.Corrupt.Status.ShouldBe(500);
        JobSpecRules.SpecNotFound.Status.ShouldBe(404);
    }

    [Fact]
    public void CanonicalHash_ChangesForEveryDocumentField()
    {
        var spec = Sample();
        var variants = new JobSpec[]
        {
            spec with { Repo = JobSpecSamples.OtherRepo },
            spec with { Commit = JobSpecSamples.OtherCommit },
            spec with { SuiteRevisionId = OtherId },
            spec with { AppDigest = JobSpecSamples.OtherDigest },
            spec with { EnvironmentRevisionId = OtherId },
            spec with { Engine = spec.Engine with { Family = "cypress" } },
            spec with { RunNamespace = JobSpec.NamespaceOf(OtherId) },
            spec with { Engine = spec.Engine with { Version = "1.51.0" } },
            spec with { Engine = spec.Engine with { ImageDigest = JobSpecSamples.OtherDigest } },
            spec with { QueueTimeoutS = spec.QueueTimeoutS + 1 },
            spec with { ExecutionTimeoutS = spec.ExecutionTimeoutS + 1 },
            spec with { Limits = spec.Limits with { MemoryMb = spec.Limits.MemoryMb + 1 } },
            spec with { Limits = spec.Limits with { WallClockS = spec.Limits.WallClockS + 1 } },
            spec with { Limits = spec.Limits with { CpuMs = 1000 } },
            spec with { SecretRefs = ["secret:API_TOKEN"] },
            spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = ["test-results"] } },
            spec with { ArtifactPolicy = spec.ArtifactPolicy with { MaxBytes = spec.ArtifactPolicy.MaxBytes + 1 } },
            spec with { ArtifactPolicy = spec.ArtifactPolicy with { Kinds = ["trace"] } },
            spec with { ArtifactPolicy = spec.ArtifactPolicy with { DefaultSensitivity = "sensitive" } },
            spec with { SideEffecting = true },
        };

        var hashes = variants.Select(variant => JobSpecCodec.Hash(JobSpecCodec.Canonicalize(variant))).ToList();
        hashes.ShouldNotContain(JobSpecCodec.Hash(JobSpecCodec.Canonicalize(spec)));
        hashes.Distinct(StringComparer.Ordinal).Count().ShouldBe(hashes.Count);
    }

    private static string Mutate(string json, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        change(node);
        return node.ToJsonString();
    }

    private static JsonNode ReverseMembers(JsonNode node) => node switch
    {
        JsonObject jsonObject => ReverseObject(jsonObject),
        JsonArray jsonArray => new JsonArray([.. jsonArray.Select(item => ReverseMembers(item!))]),
        _ => node.DeepClone(),
    };

    private static JsonObject ReverseObject(JsonObject jsonObject)
    {
        var reversed = new JsonObject();
        foreach (var pair in jsonObject.Reverse())
        {
            reversed[pair.Key] = pair.Value is null ? null : ReverseMembers(pair.Value);
        }

        return reversed;
    }
}
