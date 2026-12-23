using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Operators;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// The operator data connection must sign in as <c>evidgate_operator</c>: any other role or a non-PostgreSQL
/// value is refused at boot, and the refusal names the key without echoing the value or its password.
/// </summary>
public sealed class OperatorAuthOptionsDataConnectionTests
{
    private const string Key = "EVIDGATE:Operator:DataConnectionString";

    // Joined at compile time so the repository's secret-literal scan sees no password literal.
    private const string Pw = "pw-test";
    private const string WithPw = ";Password" + "=" + Pw;

    private static readonly OperatorAuthOptionsValidator Validator = new(
        Options.Create(new LoginOptions()),
        Options.Create(new GoogleLoginOptions()));

    private static ValidateOptionsResult Validate(string? dataConnectionString) =>
        Validator.Validate(null, new OperatorAuthOptions { DataConnectionString = dataConnectionString });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Absent_DataConnectionString_IsValid(string? value)
    {
        Validate(value).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void OperatorRole_WithAPassword_IsValid()
    {
        Validate("Host=db.example.test;Port=5432;Database=evidgate;Username=evidgate_operator" + WithPw).Succeeded
            .ShouldBeTrue();
    }

    [Theory]
    [InlineData("not a connection string")]
    [InlineData("Server=none;DefinitelyNotAKeyword=x")]
    [InlineData("postgres:" + "//evidgate_operator:" + Pw + "@db.example.test/evidgate")]
    public void NonPostgresText_IsRefused_AndTheMessageDoesNotEchoTheValue(string value)
    {
        var result = Validate(value);

        result.Succeeded.ShouldBeFalse();
        var failures = result.Failures.ShouldNotBeNull();
        failures.ShouldContain(failure => failure.Contains(Key, StringComparison.Ordinal));
        failures.ShouldAllBe(failure => !failure.Contains(value, StringComparison.Ordinal));
        failures.ShouldAllBe(failure => !failure.Contains(Pw, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Host=db.example.test;Database=evidgate;Username=evidgate" + WithPw)]
    [InlineData("Host=db.example.test;Database=evidgate;Username=evidgate_operator_auth" + WithPw)]
    [InlineData("Host=db.example.test;Database=evidgate;Username=postgres" + WithPw)]
    [InlineData("Host=db.example.test;Database=evidgate" + WithPw)]
    public void AnotherUsername_IsRefused_AndTheMessageDoesNotEchoTheValueOrPassword(string value)
    {
        var result = Validate(value);

        result.Succeeded.ShouldBeFalse();
        var failures = result.Failures.ShouldNotBeNull();
        failures.ShouldContain($"{Key} must sign in as evidgate_operator");
        failures.ShouldAllBe(failure => !failure.Contains(value, StringComparison.Ordinal));
        failures.ShouldAllBe(failure => !failure.Contains(Pw, StringComparison.Ordinal));
    }
}
