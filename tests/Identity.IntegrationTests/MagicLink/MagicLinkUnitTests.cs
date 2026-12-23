using System.Security.Cryptography;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Login.MagicLink;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink;

/// <summary>
/// Pure-logic checks of the e-mail sign-in link: the login address normaliser against the invite rules it
/// extends, the token shape, the mail message's hidden ToString, and the domain separation of the three HMACs.
/// </summary>
public sealed class MagicLinkUnitTests
{
    [Theory]
    [InlineData("member@example.test", "member@example.test")]
    [InlineData("  Member@Example.Test  ", "member@example.test")]
    [InlineData("m\uFF45mber@example.test", "member@example.test")]
    [InlineData("\uFF4D\uFF45\uFF4D\uFF42\uFF45\uFF52\uFF20\uFF45\uFF58\uFF41\uFF4D\uFF50\uFF4C\uFF45\uFF0E\uFF54\uFF45\uFF53\uFF54", "member@example.test")]
    public void Login_Normaliser_Accepts_And_Folds_Compatibility_Forms(string input, string expected)
    {
        InviteEmail.TryNormalizeForLogin(input, out var normalised).ShouldBeTrue();
        normalised.ShouldBe(expected);
    }

    [Fact]
    public void Login_Normaliser_Refuses_Quotes_Commas_Controls_And_Length_Over_254()
    {
        InviteEmail.TryNormalizeForLogin("\"quoted\"@example.test", out _).ShouldBeFalse();
        InviteEmail.TryNormalizeForLogin("a,b@example.test", out _).ShouldBeFalse();
        InviteEmail.TryNormalizeForLogin("a\nb@example.test", out _).ShouldBeFalse();
        InviteEmail.TryNormalizeForLogin("a\u0000b@example.test", out _).ShouldBeFalse();
        InviteEmail.TryNormalizeForLogin("", out _).ShouldBeFalse();
        InviteEmail.TryNormalizeForLogin(null, out _).ShouldBeFalse();

        var at254 = AddressOfLength(254);
        InviteEmail.TryNormalizeForLogin(at254, out var accepted).ShouldBeTrue();
        accepted.Length.ShouldBe(254);

        var at255 = AddressOfLength(255);
        InviteEmail.TryNormalizeForLogin(at255, out _).ShouldBeFalse();
    }

    [Fact]
    public void Invite_IsValid_And_Normalize_Keep_Their_Meaning()
    {
        const string email = "  Member@Example.Test  ";
        InviteEmail.IsValid(email).ShouldBeTrue();
        InviteEmail.Normalize(email).ShouldBe("member@example.test");
        InviteEmail.IsValid("\"quoted\"@example.test").ShouldBeFalse();
        InviteEmail.Normalize(" A,B@Example.Test ").ShouldBe("a,b@example.test");
    }

    [Fact]
    public void Token_Has_43_Base64Url_Characters()
    {
        var token = MagicLinkToken.Create();
        token.Length.ShouldBe(43);
        MagicLinkToken.IsWellFormed(token).ShouldBeTrue();
        MagicLinkToken.IsWellFormed(new string('A', 42)).ShouldBeFalse();
        MagicLinkToken.IsWellFormed(new string('A', 44)).ShouldBeFalse();
        MagicLinkToken.IsWellFormed(new string('A', 42) + "=").ShouldBeFalse();
        MagicLinkToken.IsWellFormed(null).ShouldBeFalse();
    }

    [Fact]
    public void Mail_ToString_Reveals_No_Recipient_Locale_Or_Link()
    {
        const string recipient = "member@example.test";
        const string link = "https://app.evidgate.test/sign-in/magic#t=" + "SECRET-TOKEN-CANARY";
        var mail = new MagicLinkMail(recipient, "en", link);

        var text = mail.ToString();
        text.ShouldBe(nameof(MagicLinkMail));
        text.ShouldNotContain(recipient);
        text.ShouldNotContain(link);
        text.ShouldNotContain("SECRET-TOKEN-CANARY");
    }

    [Fact]
    public void Secrets_Hash_The_Three_Purposes_With_Separate_Keys_And_Absent_Pepper_Cannot_Hash()
    {
        var absent = new MagicLinkSecrets(Options.Create(new MagicLinkOptions()));
        absent.CanHash.ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => absent.HashToken("token"));

        var pepper = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var options = new MagicLinkOptions { PepperVersion = 2 };
        options.GetType().GetProperty(nameof(MagicLinkOptions.Pepper))!.SetValue(options, pepper);
        var secrets = new MagicLinkSecrets(Options.Create(options));

        secrets.CanHash.ShouldBeTrue();
        secrets.PepperVersion.ShouldBe(2);

        const string value = "member@example.test";
        var token = Convert.ToHexString(secrets.HashToken(value));
        var browser = Convert.ToHexString(secrets.HashBrowser(value));
        var address = Convert.ToHexString(secrets.HashAddress(value));
        new[] { token, browser, address }.Distinct().Count().ShouldBe(3, "domain separation: the three purposes never share a digest");
        Convert.ToHexString(secrets.HashAddress(value)).ShouldBe(address, "the same purpose is deterministic");
    }

    private static string AddressOfLength(int total)
    {
        var domain = "@example.test";
        var local = new string('a', total - domain.Length);
        return local + domain;
    }
}
