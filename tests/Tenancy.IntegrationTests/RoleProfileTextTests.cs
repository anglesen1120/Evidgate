using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Text preparation and refusal through the routes: NFC before counting and trimming both ends, decomposed Vietnamese
/// stored composed, control/format/bidi/zero-width characters refused, and a secret-shaped value refused in every
/// member and the reason without being stored or echoed.
/// </summary>
/// <remarks>
/// The travel characters <c>\n</c>, <c>\r</c> and <c>\t</c> are allowed in the prose members and reason, never in the
/// name. The stored document is read from the row's columns; hashes are recomputed independently over the composed
/// form, so a whitespace or normalisation difference would change the hash and fail.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileTextTests : IClassFixture<TenancyHostPool>
{
    private const string Composed = "Tiếng Việt";
    private const string Decomposed = "Tie\u0302\u0301ng Vie\u0323\u0302t";

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileTextTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>Decomposed Vietnamese input is stored composed (NFC) in every text member, and hashed as composed.</summary>
    [Fact]
    public async Task DecomposedVietnamese_IsStoredComposed()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document(Composed, Composed, Composed, "vi");
        document["name"] = Decomposed;
        document["description"] = Decomposed;
        document["style_instructions"] = Decomposed;

        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document, Decomposed));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, created.Id(), 1);

        stored.Content["name"]!.GetValue<string>().ShouldBe(Composed);
        stored.Content["description"]!.GetValue<string>().ShouldBe(Composed);
        stored.Content["style_instructions"]!.GetValue<string>().ShouldBe(Composed);
        stored.Reason.ShouldBe(Composed);
        stored.ContentHash.ShouldBe(RoleProfileCalls.HashOf(RoleProfileCalls.Document(Composed, Composed, Composed, "vi")));
        created.Text("content_hash").ShouldBe(stored.ContentHash);

        var composedSave = await RoleProfileCalls.SaveAsync(
            world,
            created.Id(),
            RoleProfileCalls.SaveBody(RoleProfileCalls.Document(Composed, Composed, Composed, "vi")),
            RoleProfileCalls.Tag(1));

        composedSave.Status.ShouldBe(HttpStatusCode.OK, "the same content after NFC is a no-op against the composed head");
    }

    /// <summary>Leading and trailing whitespace is trimmed before validation and storage on every text member.</summary>
    [Fact]
    public async Task WhitespaceEnds_AreTrimmed()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document("  Release reviewer\t ", " line one\nline two \r\n", "  Keep it short  ");

        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document, "  seeded reason  "));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, created.Id(), 1);

        stored.Content["name"]!.GetValue<string>().ShouldBe("Release reviewer");
        stored.Content["description"]!.GetValue<string>().ShouldBe("line one\nline two");
        stored.Content["style_instructions"]!.GetValue<string>().ShouldBe("Keep it short");
        stored.Reason.ShouldBe("seeded reason");
        stored.ContentHash.ShouldBe(RoleProfileCalls.HashOf(RoleProfileCalls.Document("Release reviewer", "line one\nline two", "Keep it short")));
    }

    /// <summary>A name with an empty trimmed value is refused rather than stored blank.</summary>
    [Fact]
    public async Task BlankName_IsRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith("name", "   "));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(refused).Any(detail => detail.Path == "/content/name").ShouldBeTrue();
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith("name", "Reviewer"));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>Control characters, format characters, bidi controls and zero-width characters are refused in any text.</summary>
    [Theory]
    [InlineData("name", "Release\u0001reviewer")]
    [InlineData("description", "Reviews releases\u007F")]
    [InlineData("style_instructions", "Be\u200Bconcise")]
    [InlineData("reason", "seeded\u202Etext")]
    [InlineData("name", "\u2066Release reviewer")]
    [InlineData("description", "Reviews\ufeffreleases")]
    [InlineData("style_instructions", "Line\u0085break")]
    public async Task ControlFormatBidiOrZeroWidth_IsRefused(string member, string value)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, value));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "invalid_text");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, "Reviews releases"));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>Newlines, carriage returns and tabs are allowed in description, instructions and reason, never in a name.</summary>
    [Fact]
    public async Task NewlinesAllowedInProseAndReason_RefusedInName()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document(
            description: "line one\nline two\r\nline three\ttabbed",
            instructions: "step one\nstep two\ttabbed",
            language: "en");
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var badName = RoleProfileCalls.Document();
        badName["name"] = "Release\nreviewer";

        var refusedName = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(badName));
        RoleProfileCalls.ShouldRefuse(refusedName, "/content/name", "invalid_text");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document, "reason\nwith\ttabs\r"));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, accepted.Id(), 1);
        stored.Content["description"]!.GetValue<string>().ShouldBe("line one\nline two\r\nline three\ttabbed");
        stored.Content["style_instructions"]!.GetValue<string>().ShouldBe("step one\nstep two\ttabbed");
        stored.Reason.ShouldBe("reason\nwith\ttabs");
    }

    /// <summary>A secret-shaped value in any create member or reason is refused, not stored and not echoed.</summary>
    [Theory]
    [InlineData("name", "github")]
    [InlineData("description", "password")]
    [InlineData("style_instructions", "jwt")]
    [InlineData("reason", "pem")]
    public async Task Secret_InCreateMember_IsRefusedNotStoredNotEchoed(string member, string shape)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var secret = SecretOf(shape);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, secret));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "secret_value_detected");
        refused.Body.GetRawText().ShouldNotContain(secret);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, "Ordinary guidance text"));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A secret-shaped value on a save is refused with nothing appended, and not echoed.</summary>
    [Fact]
    public async Task Secret_InSaveDocumentOrReason_IsRefusedNotStoredNotEchoed()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        foreach (var member in new[] { "name", "description", "style_instructions", "reason" })
        {
            var secret = SecretOf(member == "reason" ? "password" : "github");
            var refused = await RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveWith(member, secret), RoleProfileCalls.Tag(1));

            RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "secret_value_detected");
            refused.Body.GetRawText().ShouldNotContain(secret);
            await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        }

        var accepted = await RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveWith("reason", "Changed guidance"), RoleProfileCalls.Tag(1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A save carrying a secret in the retired content is refused, with the stored version intact.</summary>
    [Fact]
    public async Task Secret_OnRetiredSave_IsRefusedWithNothingAppended()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var secret = SecretOf("jwt");

        var refused = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveWith("style_instructions", secret, retired: true), RoleProfileCalls.Tag(1));

        RoleProfileCalls.ShouldRefuse(refused, "/content/style_instructions", "secret_value_detected");
        refused.Body.GetRawText().ShouldNotContain(secret);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var accepted = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveWith("style_instructions", "Retired guidance", retired: true), RoleProfileCalls.Tag(1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A secret inside a longer prose value in any create member or reason is refused, not stored and not echoed.</summary>
    [Theory]
    [InlineData("name", "mid_sentence")]
    [InlineData("description", "second_line")]
    [InlineData("style_instructions", "markdown")]
    [InlineData("reason", "mid_sentence")]
    [InlineData("description", "url_credentials")]
    [InlineData("style_instructions", "bold_in_word")]
    [InlineData("description", "labelled")]
    public async Task ProseSecret_InCreateMember_IsRefusedNotStoredNotEchoed(string member, string form)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var secret = form == "url_credentials" ? "postgres://user:" + "hunter2@db.example.test/app" : SecretOf("github");
        var value = form switch
        {
            "second_line" => $"line one\n{secret}\nline three",
            "markdown" => $"Run it: `{secret}` now.",
            "url_credentials" => $"Run curl {secret} now.",
            "bold_in_word" => $"see**{secret}**now",
            "labelled" => $"key:{secret}",
            _ => $"Log in with {secret} first.",
        };
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, value));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "secret_value_detected");
        refused.Body.GetRawText().ShouldNotContain(secret);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
    }

    /// <summary>The shapes only model-facing text is refused for, on create members and the reason.</summary>
    [Theory]
    [InlineData("style_instructions", "db_password: Hunter", "2!2024")]
    [InlineData("description", "Mật khẩu: Matkhau", "2024abc")]
    [InlineData("reason", "Use Bearer token", "9abc now.")]
    [InlineData("name", "xong.0123456789abcdef", "0123456789abcdef")]
    public async Task ModelTextSecret_InCreateMember_IsRefusedNotStored(string member, string head, string tail)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, head + tail));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "secret_value_detected");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
    }

    /// <summary>Ordinary prose that mentions a token, a password or Basic QA is accepted, not mistaken for a secret.</summary>
    [Theory]
    [InlineData("name", "Basic QA")]
    [InlineData("description", "token is expired")]
    [InlineData("style_instructions", "Verify the CSRF token is rejected after logout.")]
    [InlineData("reason", "Verify the CSRF token is rejected after logout.")]
    [InlineData("style_instructions", "Include basic positive/negative cases for bearer authentication-oriented screens.")]
    [InlineData("description", "Bao gồm các trường hợp basic tích cực/tiêu cực, chạy kiểm-thử/thanh-toán/bước-2.")]
    public async Task PlainProse_InCreateMember_IsAccepted(string member, string value)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, value));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, accepted.Id(), 1);
        RoleProfileCalls.StoredValue(stored, member).ShouldBe(value);
    }

    private static string SecretOf(string shape) => shape switch
    {
        "github" => AiSettingsCalls.Secrets.GitHubToken(),
        "jwt" => AiSettingsCalls.Secrets.Jwt(),
        "pem" => AiSettingsCalls.Secrets.PemPrivateKey(),
        _ => AiSettingsCalls.Secrets.PasswordAssignment(),
    };
}
