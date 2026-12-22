using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>A destination the audit writer would refuse as a credential is left out rather than failing the call.</summary>
public sealed class HealingOptInAuditMetadataTests
{
    [Fact]
    public void An_ordinary_destination_is_named() =>
        HealingOptInAudit.Metadata("api.example.test")
            .ShouldHaveSingleItem().Value.ShouldBe("api.example.test");

    [Fact]
    public void A_destination_that_reads_as_a_credential_is_left_out() =>
        HealingOptInAudit.Metadata(new string('a', 48) + ".openai.azure.com").ShouldBeEmpty();
}
