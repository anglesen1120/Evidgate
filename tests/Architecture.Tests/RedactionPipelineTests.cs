using System.Diagnostics;
using System.Text;
using Evidgate.BuildingBlocks.Observability.Redaction;
using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// The egress masking step: a payload that leaves for an AI provider carries none of the secret-shaped or personal
/// values it was built from, the pass that follows refuses what the first one missed in an encoded form, and the report
/// says what was done without holding a single value. Pure functions; no database.
/// </summary>
public sealed class RedactionPipelineTests
{
    // Built at runtime so no scanner sees a literal credential in the source.
    private static readonly string Password = "hunter2" + "hunter2";
    private static readonly string BearerToken = "abcdef0123456789" + "abcdef0123456789";
    private static readonly string ApiKey = "sk-" + "A1b2C3d4E5f6G7h8I9j0K1l2";
    private static readonly string CardNumber = "4111 1111 " + "1111 1111";
    private static readonly string Signature = "Ab%2Fc9dQ" + "7xLm4PzR%3D";

    private static readonly RedactionPipeline Pipeline = new();

    public static TheoryData<string, string, string> Secrets => new()
    {
        { "password", "password=" + Password, "credential_assignment" },
        { "cookie", "Cookie: session=" + "abc123def456ghi789", "cookie|credential_assignment" },
        { "authorization", "Authorization: Bearer " + BearerToken, "authorization_header" },
        { "bearer in prose", "the token is Bearer " + BearerToken + " ok", "bearer_token" },
        { "email", "contact jane.doe" + "@example.com now", "email" },
        { "vn phone", "call 0912 345 " + "678 now", "phone" },
        { "international phone", "call +84 912 345 " + "678 now", "phone" },
        { "api key", "key " + ApiKey + " end", "api_key_shape" },
        { "private key", "-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASC\n-----END PRIVATE KEY-----", "private_key" },
        { "dom input value", "<input id=\"card\" value=\"" + CardNumber + "\">", "input_value" },
        { "playwright fill", "await page.fill('#card', '" + CardNumber + "');", "input_value" },
        { "relative signed link", "a[href=\"/files/r.pdf?sv=2024-01-01&sp=r&sig=" + Signature + "\"]", "signed_url" },
        { "signature first", "GET https://cdn.example.test/r?Signature=" + Signature + "&Expires=1", "signed_url" },
        { "marker with a tail", "/r?sig=[redacted:signed_url]" + Signature, "signed_url" },
        { "entity inside a signature", "/r?sig=AB&amp;#x2B;" + Signature, "signed_url" },
        { "entity quote closes the link", "open(&#39;/r?sig=" + Signature + "&#39;, 1)", "signed_url" },
        { "entity ampersand ends the signature", "/r?sig=" + Signature + "&#x26;Expires=1", "signed_url" },
        { "html escaped signature", "<a href=\"/r?a=1&amp;X-Goog-Signature=" + Signature + "\">", "signed_url" },
    };

    [Theory]
    [MemberData(nameof(Secrets))]
    public void Redact_MasksEveryClassOfSecretWithoutLeavingTheValue(string label, string payload, string ruleId)
    {
        var outcome = Pipeline.Redact("before\n" + payload + "\nafter");

        outcome.Blocked.ShouldBeFalse(label);
        outcome.Report.Findings.ShouldContain(f => ruleId.Split('|').Contains(f.RuleId), label);
        foreach (var value in new[] { Password, BearerToken, ApiKey, CardNumber, Signature, "jane.doe", "0912 345", "+84 912", "abc123def456ghi789", "MIIEvQIBADANBg" })
        {
            if (payload.Contains(value, StringComparison.Ordinal))
            {
                outcome.Text.ShouldNotContain(value, customMessage: label);
            }
        }

        outcome.Text.ShouldStartWith("before\n");
        outcome.Text.ShouldEndWith("\nafter");
    }

    public static TheoryData<string, NormalizationForm> VietnameseForms => new()
    {
        { "Mật khẩu", NormalizationForm.FormC },
        { "Mật khẩu", NormalizationForm.FormD },
        { "mật mã", NormalizationForm.FormD },
        { "Khóa bí mật", NormalizationForm.FormC },
        { "Khóa bí mật", NormalizationForm.FormD },
        // The same word with the tone mark on the second vowel.
        { "Khoá bí mật", NormalizationForm.FormC },
        { "Khoá bí mật", NormalizationForm.FormD },
        { "mat khau", NormalizationForm.FormC },
    };

    [Theory]
    [MemberData(nameof(VietnameseForms))]
    public void Redact_VietnameseLabelledCredential_MasksTheValueOnly(string label, NormalizationForm form)
    {
        var value = "Hunter" + "2!2024";
        var payload = ("Đăng nhập bằng " + label + ": " + value + ". Sau đó mở trang chủ.").Normalize(form);

        var outcome = Pipeline.Redact(payload);

        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldBe(payload.Replace(value, "[redacted:labelled_credential]", StringComparison.Ordinal));
        outcome.Report.Findings.ShouldHaveSingleItem().RuleId.ShouldBe("labelled_credential");
    }

    [Theory]
    [InlineData(NormalizationForm.FormC)]
    [InlineData(NormalizationForm.FormD)]
    public void Redact_VietnamesePasswordPolicyProse_StaysReadable(NormalizationForm form)
    {
        var payload = "Mật khẩu: tối thiểu 8 ký tự, có chữ và số.\nKhóa bí mật: bắt buộc.".Normalize(form);

        var outcome = Pipeline.Redact(payload);

        outcome.Text.ShouldBe(payload);
        outcome.Report.Findings.ShouldBeEmpty();
    }

    // The digits "049-4466659" inside the id read as a phone number.
    private const string PhoneShapedId = "01a2a217-6116-70e4-a049-4466659b3f9c";

    [Fact]
    public void Redact_PhoneShapedRecordId_IsSentUnchanged()
    {
        var payload = "item " + PhoneShapedId + " and " + PhoneShapedId.ToUpperInvariant();

        var outcome = Pipeline.Redact(payload);

        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldBe(payload);
        outcome.Report.Findings.ShouldBeEmpty();
    }

    // The rules alone: the second pass decodes hex groups, and can refuse a whole payload for an unlucky id.
    [Fact]
    public void Apply_TenThousandGeneratedIds_AreUnchanged()
    {
        var counts = new Dictionary<string, int>();
        for (var index = 0; index < 10_000; index++)
        {
            var line = "item " + Guid.CreateVersion7();

            RedactionRules.Apply(line, counts).ShouldBe(line);
        }

        counts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("call 0912345" + "678 about " + PhoneShapedId, "0912345" + "678")]
    [InlineData(PhoneShapedId + " 0912345" + "678", "0912345" + "678")]
    [InlineData(PhoneShapedId + "-0912345" + "678", "0912345" + "678")]
    [InlineData("call 0912-345-" + "678 now", "0912-345-" + "678")]
    // Not a UUID: the last group one short and one over, and the third group one short.
    [InlineData("01a2a217-6116-70e4-a049-0446665" + "9123", "0446665" + "9123")]
    [InlineData("01a2a217-6116-70e4-a049-0446665" + "9123ab", "0446665" + "9123")]
    [InlineData("01a2a217-6116-70e-a049-4466659b3f9c", "049-4466659")]
    public void Redact_PhoneRule_StillMasksNumbersOutsideARecordId(string payload, string number)
    {
        var outcome = Pipeline.Redact(payload);

        outcome.Text.ShouldNotContain(number);
        outcome.Report.Findings.ShouldContain(finding => finding.RuleId == "phone");
    }

    [Fact]
    public void Redact_LeavesBenignTextByteIdentical()
    {
        const string benign = "Step 3 failed: expected '#checkout' to be visible after 30000ms\nat tests/cart.spec.ts:42\n";

        var outcome = Pipeline.Redact(benign);

        outcome.Text.ShouldBe(benign);
        outcome.Blocked.ShouldBeFalse();
        outcome.Report.Findings.ShouldBeEmpty();
    }

    [Fact]
    public void Redact_IsDeterministic()
    {
        var payload = "a jane.doe" + "@example.com b password=" + Password + " c";

        var first = Pipeline.Redact(payload);
        var second = new RedactionPipeline().Redact(payload);

        second.Text.ShouldBe(first.Text);
        second.Report.Hash.ShouldBe(first.Report.Hash);
    }

    [Fact]
    public void Redact_ReportNamesRuleAndFieldAndCountButNeverTheValue()
    {
        var payload = new PromptContextBuilder()
            .Build([new PromptSegment(PromptSegmentKind.Log, "rec-1", "mail jane.doe" + "@example.com and bob@example.org")])
            .Payload;

        var outcome = Pipeline.Redact(payload);

        outcome.Report.Findings.ShouldHaveSingleItem().ShouldBe(new RedactionFinding("email", "segment:1", 2));
        var json = outcome.Report.ToJson();
        json.ShouldNotContain("jane");
        json.ShouldNotContain("example");
        outcome.Report.RuleVersion.ShouldBe(RedactionRules.Version);
    }

    [Fact]
    public void Redact_Base64EncodedSecret_IsBlockedNotSent()
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("password=" + Password));

        var outcome = Pipeline.Redact("note " + encoded + " end");

        outcome.Blocked.ShouldBeTrue();
        outcome.Text.ShouldBeEmpty();
        outcome.Report.Findings.ShouldContain(f => f.RuleId == "residual_base64");
    }

    [Fact]
    public void Redact_PercentEncodedSecret_IsBlockedNotSent()
    {
        var outcome = Pipeline.Redact("url ?password%3D" + Password + " end");

        outcome.Blocked.ShouldBeTrue();
        outcome.Text.ShouldBeEmpty();
        outcome.Report.Findings.ShouldContain(f => f.RuleId == "residual_urlencoded");
    }

    [Fact]
    public void Redact_UnicodeEscapedSecret_IsBlockedNotSent()
    {
        var outcome = Pipeline.Redact("json \\u0070assword=" + Password + " end");

        outcome.Blocked.ShouldBeTrue();
        outcome.Text.ShouldBeEmpty();
        outcome.Report.Findings.ShouldContain(f => f.RuleId == "residual_unicode_escape");
    }

    [Fact]
    public void Redact_OneMegabytePayload_FinishesInsideTheBudgetUnblocked()
    {
        var line = "GET /api/cart 200 12ms jane.doe" + "@example.com password=" + Password + "\n";
        var text = new StringBuilder();
        while (text.Length < 1_000_000)
        {
            text.Append(line);
        }

        var clock = Stopwatch.StartNew();
        var outcome = Pipeline.Redact(text.ToString());
        clock.Stop();

        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldNotContain(Password);
        outcome.Text.ShouldNotContain("jane.doe");
        clock.Elapsed.ShouldBeLessThan(RedactionPipeline.Budget);
    }

    [Fact]
    public void Redact_SecretAcrossAWindowBoundary_StaysMaskedWhenTheLineIsShorterThanTheWindow()
    {
        var filler = new string('x', RedactionPipeline.MaxWindowChars - 20);
        var payload = filler + "\npassword=" + Password + "\n" + filler;

        var outcome = Pipeline.Redact(payload);

        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldNotContain(Password);
    }

    [Theory]
    [InlineData("\\n", true)]
    [InlineData("\\r\\n", true)]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    [InlineData("\\n", false)]
    [InlineData("\\r\\n", false)]
    public void Redact_PrivateKeyBody_MasksEscapedAndActualLineBreaks(string lineBreak, bool includeEnd)
    {
        var body = string.Concat("MIIEvQIBADANBg", "kqhkiG9w0BAQEFAASC");
        var end = includeEnd ? lineBreak + "-----END RSA PRIVATE KEY-----" : string.Empty;
        var payload = "before \"-----BEGIN RSA PRIVATE KEY-----" + lineBreak + body + end + "\" after";
        var control = Pipeline.Redact("before \"" + body + "\" after");
        control.Blocked.ShouldBeFalse();
        control.Text.ShouldContain(body);

        var outcome = Pipeline.Redact(payload);

        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldBe("before \"[redacted:private_key]\" after");
        outcome.Report.Findings.ShouldContain(finding => finding.RuleId == "private_key");
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("'")]
    public void Redact_QuotedAuthorizationName_MasksBasicCredentials(string quote)
    {
        var credential = string.Concat("plain", "-basic-credential");
        var payload = "{" + quote + "Authorization" + quote + ": " + quote + "Basic " + credential + quote + "}";
        var redactor = new SecretRedactor();
        redactor.RedactText("{\"Header\": \"Basic " + credential + "\"}").ShouldContain(credential);

        var logText = redactor.RedactText(payload);
        var outcome = Pipeline.Redact(payload);

        logText.ShouldNotContain(credential);
        logText.ShouldContain(SecretRedactor.Mask);
        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldNotContain(credential);
        outcome.Report.Findings.ShouldContain(finding => finding.RuleId == "authorization_header");
    }

    [Theory]
    [InlineData("Authorization", "Basic")]
    [InlineData("Authorization", "Bearer")]
    [InlineData("authorization", "Basic")]
    public void RedactText_ExistingAuthorizationHeader_KeepsItsMaskedLogOutput(string header, string scheme)
    {
        var credential = string.Concat("plain", "-header-credential");
        var redactor = new SecretRedactor();

        var result = redactor.RedactText(header + ": " + scheme + " " + credential + "\nnext line");

        result.ShouldBe(header + ": " + SecretRedactor.Mask + "\nnext line");
    }

    [Theory]
    [InlineData("{\"Authorization\": ***}")]
    [InlineData("{\"Authorization\": *** \t}")]
    [InlineData("Authorization: ***")]
    public void RedactText_AlreadyMaskedAuthorization_IsIdempotent(string payload)
    {
        var redactor = new SecretRedactor();

        var result = redactor.RedactText(payload);

        result.ShouldBe(payload);
        redactor.RedactText(result).ShouldBe(result);
    }

    [Theory]
    [InlineData("\"authorization\"")]
    [InlineData("'authorization'")]
    [InlineData("Authorization")]
    public void RedactText_AuthorizationMaskFollowedByOpaqueTail_MasksTheTail(string header)
    {
        var tail = string.Concat("opaque", "tail");
        var redactor = new SecretRedactor();
        var control = header + ": ***";
        redactor.RedactText(control).ShouldBe(control);

        var result = redactor.RedactText(control + " " + tail);

        result.ShouldBe(control);
        result.ShouldNotContain(tail);
        redactor.RedactText(result).ShouldBe(result);
    }

    [Fact]
    public void RedactTextCounted_AuthorizationMaskTailAfterLongWhitespace_CompletesWithoutTimeout()
    {
        var redactor = new SecretRedactor();
        var counts = new Dictionary<string, int>();
        _ = redactor.RedactTextCounted("\"authorization\": *** x", counts, 100);
        counts.Clear();
        var payload = "\"authorization\":" + new string(' ', 20_000) + "*** x";

        var clock = Stopwatch.StartNew();
        var result = redactor.RedactTextCounted(payload, counts, payload.Length);
        clock.Stop();

        result.ShouldBe("\"authorization\": ***");
        counts.ShouldContainKeyAndValue("authorization_header", 1);
        counts.ShouldNotContainKey("regex_timeout");
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Redact_EmptyPayload_IsEmptyAndNotBlocked()
    {
        var outcome = Pipeline.Redact(string.Empty);

        outcome.Text.ShouldBeEmpty();
        outcome.Blocked.ShouldBeFalse();
    }
}

/// <summary>The report hash is what a call row stores: stable for the same findings, sensitive to any change.</summary>
public sealed class RedactionReportHashTests
{
    private static RedactionReport Report(params RedactionFinding[] findings) => new("evg-redact-v1", findings);

    [Fact]
    public void Hash_SameFindings_SameHash()
    {
        var a = Report(new RedactionFinding("email", "segment:a", 2));
        var b = Report(new RedactionFinding("email", "segment:a", 2));

        a.Hash.ShouldBe(b.Hash);
        a.Hash.ShouldStartWith("sha256:");
    }

    [Fact]
    public void Matches_IgnoresMemberOrderOfTheStoredJson()
    {
        var report = Report(new RedactionFinding("email", "segment:a", 2));
        var reordered =
            "{\"findings\":[{\"rule_id\":\"email\",\"field_path\":\"segment:a\",\"count\":2}],\"rule_version\":\"evg-redact-v1\"}";

        RedactionReport.Matches(reordered, report.Hash).ShouldBeTrue();
    }

    [Fact]
    public void Matches_TamperedReport_IsRefused()
    {
        var report = Report(new RedactionFinding("email", "segment:a", 2));
        var tampered = Report(new RedactionFinding("email", "segment:a", 1)).ToJson();

        RedactionReport.Matches(tampered, report.Hash).ShouldBeFalse();
    }
}
