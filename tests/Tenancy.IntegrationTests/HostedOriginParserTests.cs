using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The hosted-origin parser's pure rules: every spelling it accepts and every shape it refuses.</summary>
public sealed class HostedOriginParserTests
{
    [Theory]
    [InlineData("https://staging.example.com", "https://staging.example.com")]
    [InlineData("https://staging.example.com:443", "https://staging.example.com")]
    [InlineData("https://staging.example.com:8443", "https://staging.example.com:8443")]
    [InlineData("HTTPS://STAGING.EXAMPLE.COM", "https://staging.example.com")]
    [InlineData("HTTPS://STAGING.EXAMPLE.COM:8443", "https://staging.example.com:8443")]
    [InlineData("https://a-b.example.co.uk", "https://a-b.example.co.uk")]
    [InlineData("https://a.b", "https://a.b")]
    [InlineData("https://a1.b2.example.com:1", "https://a1.b2.example.com:1")]
    [InlineData("https://staging.example.com:65535", "https://staging.example.com:65535")]
    [InlineData("https://123.example.com", "https://123.example.com")]
    [InlineData("https://xn--bcher-kva.example.com", "https://xn--bcher-kva.example.com")]
    [InlineData("https://bücher.example.com", "https://xn--bcher-kva.example.com")]
    [InlineData("https://bücher.example.com:443", "https://xn--bcher-kva.example.com")]
    [InlineData("https://münchen.de:8443", "https://xn--mnchen-3ya.de:8443")]
    [InlineData("https://例え.テスト", "https://xn--r8jz45g.xn--zckzah")]
    [InlineData("https://example。com", "https://example.com")]
    [InlineData("https://example。com:8443", "https://example.com:8443")]
    public void Parse_AcceptedSpellings_ReturnsCanonicalOrigin(string text, string rendered)
    {
        var origin = HostedOriginParser.Parse(text, out var reason);

        origin.ShouldNotBeNull(reason);
        origin.Render().ShouldBe(rendered);
        reason.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("https://", "empty_host")]
    [InlineData("https://:8443", "empty_host")]
    [InlineData("http://staging.example.com", "scheme_not_https")]
    [InlineData("ftp://staging.example.com", "scheme_not_https")]
    [InlineData("staging.example.com", "scheme_not_https")]
    [InlineData("https:/staging.example.com", "scheme_not_https")]
    [InlineData("https://user@staging.example.com", "user_info")]
    [InlineData("https://user:pass@staging.example.com", "user_info")]
    [InlineData("https://@staging.example.com", "user_info")]
    [InlineData("https://staging.example.com/", "path")]
    [InlineData("https://staging.example.com/path", "path")]
    [InlineData("https://staging.example.com?x=1", "query")]
    [InlineData("https://staging.example.com#frag", "fragment")]
    [InlineData("https://*.example.com", "wildcard")]
    [InlineData("https://staging.*.example.com", "wildcard")]
    [InlineData("https://*.example.com:8443", "wildcard")]
    [InlineData("https://127.0.0.1", "address_literal")]
    [InlineData("https://127.0.0.1:8443", "address_literal")]
    [InlineData("https://0.0.0.0", "address_literal")]
    [InlineData("https://2130706433", "address_literal")]
    [InlineData("https://0x7f000001", "address_literal")]
    [InlineData("https://0x7f.1", "address_literal")]
    [InlineData("https://0177.0.0.1", "address_literal")]
    [InlineData("https://127.1", "address_literal")]
    [InlineData("https://0x7f.0x0.0x0.0x1", "address_literal")]
    [InlineData("https://[::1]", "address_literal")]
    [InlineData("https://[::1]:8443", "address_literal")]
    [InlineData("https://::1", "address_literal")]
    [InlineData("https://2001:db8::1", "address_literal")]
    [InlineData("https://staging.example.com:443:80", "address_literal")]
    [InlineData("https://localhost", "blocked_name")]
    [InlineData("https://LOCALHOST", "blocked_name")]
    [InlineData("https://localhost:8443", "blocked_name")]
    [InlineData("https://app.localhost", "blocked_name")]
    [InlineData("https://staging.local", "blocked_name")]
    [InlineData("https://db.internal", "blocked_name")]
    [InlineData("https://intranet", "blocked_name")]
    [InlineData("https://example.com.", "trailing_dot")]
    [InlineData("https://localhost.", "trailing_dot")]
    [InlineData("https://staging.local.", "trailing_dot")]
    [InlineData("https://example..com", "label_length")]
    [InlineData("https://.example.com", "label_length")]
    [InlineData("https://-bad.example.com", "label_shape")]
    [InlineData("https://bad-.example.com", "label_shape")]
    [InlineData("https://bad_host.example.com", "label_shape")]
    [InlineData("https://staging.example.com:", "port_empty")]
    [InlineData("https://staging.example.com:0", "port_invalid")]
    [InlineData("https://staging.example.com:65536", "port_invalid")]
    [InlineData("https://staging.example.com:999999", "port_invalid")]
    [InlineData("https://staging.example.com:+443", "port_invalid")]
    [InlineData("https://staging.example.com:-1", "port_invalid")]
    [InlineData("https://staging.example.com:44a", "port_invalid")]
    [InlineData("https://staging.example.com:٤٤٣", "port_invalid")]
    [InlineData("https://exa%6dle.com", "invalid_character")]
    [InlineData("https://exa\\mple.com", "invalid_character")]
    [InlineData("https://exa mple.com", "invalid_character")]
    [InlineData("https://staging.example.com ", "invalid_character")]
    [InlineData("https://staging.example.com\n", "invalid_character")]
    [InlineData("https://staging.example.com\u0000", "invalid_character")]
    [InlineData("https://staging.example.com\u200b", "invalid_character")]
    public void Parse_RefusedSpellings_ReturnsNullWithReason(string text, string reason)
    {
        HostedOriginParser.Parse(text, out var refusal).ShouldBeNull();

        refusal.ShouldBe(reason);
    }

    [Theory]
    [InlineData("https://ｌｏｃａｌｈｏｓｔ", "blocked_name")]
    [InlineData("https://１２７。０。０。１", "address_literal")]
    [InlineData("https://ｓｔａｇｉｎｇ。ｌｏｃａｌ", "blocked_name")]
    [InlineData("https://staging。internal", "blocked_name")]
    [InlineData("https://例え。テスト.", "trailing_dot")]
    public void Parse_InternationalMapping_CannotHideABlockedHost(string text, string reason)
    {
        HostedOriginParser.Parse(text, out var refusal).ShouldBeNull();

        refusal.ShouldBe(reason);
    }

    [Fact]
    public void Parse_HostLengthBoundary_Accepts253AndRefuses254()
    {
        var label63 = new string('a', 63);
        var atLimit = $"{label63}.{label63}.{label63}.{new string('b', 61)}";
        var overLimit = $"{label63}.{label63}.{label63}.{new string('b', 62)}";

        HostedOriginParser.Parse($"https://{atLimit}", out _).ShouldNotBeNull();
        HostedOriginParser.Parse($"https://{overLimit}", out var reason).ShouldBeNull();
        reason.ShouldBe("host_too_long");

        HostedOriginParser.Parse($"https://{new string('c', 64)}.example.com", out reason).ShouldBeNull();
        reason.ShouldBe("label_length");
    }
}
