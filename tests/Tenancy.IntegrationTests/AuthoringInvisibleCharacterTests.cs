using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The prompt and the translation check read the same code points out of a record, so a translation is never refused
/// for dropping a character the model was not sent. Pure functions; no database.
/// </summary>
public sealed class AuthoringInvisibleCharacterTests
{
    [Theory]
    [InlineData(0x0007)]
    [InlineData(0x00AD)]
    [InlineData(0x034F)]
    [InlineData(0x200B)]
    [InlineData(0x2028)]
    [InlineData(0x3164)]
    [InlineData(0xFE0F)]
    [InlineData(0xE0041)]
    public void PromptAndTranslationCheck_InvisibleCharacterInsideANumber_ReadTheSameText(int scalar)
    {
        var field = "Pay order 1" + char.ConvertFromUtf32(scalar) + "2345 now";
        var sent = InvisibleCharacters.AsPromptReads(field);

        new PromptContextBuilder().Build([new PromptSegment(PromptSegmentKind.Record, "rec-1", field)])
            .Body.ShouldContain(sent);
        // What the model saw is all a translation can carry over.
        GenerationTranslationStructure.Keeps(
            new GenerationTarget(Guid.Empty, Guid.Empty, "medium", 0, field, null, null, null, string.Empty),
            new ChecklistDraftItem("Thanh toán " + sent, null, "medium", false)).ShouldBeTrue();
    }

    [Fact]
    public void AsPromptReads_NothingInvisible_ReturnsTheSameInstance()
    {
        const string text = "Thanh toán đơn hàng 😀\n";

        InvisibleCharacters.AsPromptReads(text).ShouldBeSameAs(text);
    }
}
