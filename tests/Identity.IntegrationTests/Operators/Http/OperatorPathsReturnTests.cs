using Evidgate.Modules.Identity.Operators;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The allow-list of sign-in return paths, console paths included.</summary>
public sealed class OperatorPathsReturnTests
{
    private static readonly string[] AcceptedConsolePaths =
    [
        "/internal/operator/console/",
        "/internal/operator/console/sign-in",
        "/internal/operator/console/en/settings",
        "/internal/operator/console/vi/settings",
        "/internal/operator/console/en/settings/",
        "/internal/operator/console/vi/a-b_c/D9",
    ];

    private static readonly string[] Refused =
    [
        "",
        "//evil.test/internal/operator/console/",
        "https://evil.test/internal/operator/console/",
        "//evil.test",
        "/internal/operator/console//en/settings",
        "/internal/operator/console/%2F/etc/passwd",
        "/internal/operator/console/%2e%2e/settings",
        "/internal/operator/console/en/../vi/settings",
        "/internal/operator/console/en/./settings",
        "/internal/operator/console/en\\settings",
        "/internal/operator/console/en/settings?x=1",
        "/internal/operator/console/en/settings#frag",
        "/internal/operator/console/en/set tings",
        "/internal/operator/console/en/sét",
        "/internal/operator/console/en/%0a",
        "/internal/operator/session",
        "/internal/operator/session/../console/en",
        "/internal/operator/console",
        " /internal/operator/console/",
        "/internal/operator/console/en/settings\r\nX-Injected: 1",
        "/internal/operator/console/en/\u0000settings",
    ];

    [Theory]
    [InlineData("/internal/operator/session")]
    [InlineData("/internal/operator/")]
    public void The_session_paths_stay_accepted_with_or_without_a_console(string requested)
    {
        OperatorPaths.ResolveReturn(requested, consolePresent: false).ShouldBe(requested);
        OperatorPaths.ResolveReturn(requested, consolePresent: true).ShouldBe(requested);
    }

    [Fact]
    public void Every_safe_console_path_is_accepted_and_returned_unchanged()
    {
        foreach (var path in AcceptedConsolePaths)
        {
            OperatorPaths.IsConsoleReturn(path).ShouldBeTrue(path);
            OperatorPaths.ResolveReturn(path, consolePresent: false).ShouldBe(path, path);
            OperatorPaths.ResolveReturn(path, consolePresent: true).ShouldBe(path, path);
        }
    }

    [Fact]
    public void A_console_path_cannot_exceed_the_length_limit()
    {
        var prefix = "/internal/operator/console/";
        var atLimit = prefix + new string('a', 200 - prefix.Length);
        var tooLong = prefix + new string('a', 201 - prefix.Length);

        OperatorPaths.ResolveReturn(atLimit, consolePresent: true).ShouldBe(atLimit);
        OperatorPaths.ResolveReturn(tooLong, consolePresent: true).ShouldBe(OperatorPaths.ConsoleHome);
    }

    [Theory]
    [MemberData(nameof(RefusedPaths))]
    public void Anything_else_falls_back_to_the_console_home_or_the_session_path(string requested)
    {
        OperatorPaths.IsConsoleReturn(requested).ShouldBeFalse(requested);
        OperatorPaths.ResolveReturn(requested, consolePresent: true).ShouldBe("/internal/operator/console/");
        OperatorPaths.ResolveReturn(requested, consolePresent: false).ShouldBe("/internal/operator/session");
    }

    [Fact]
    public void An_absent_return_path_takes_the_default_for_the_host()
    {
        OperatorPaths.ResolveReturn(null, consolePresent: true).ShouldBe("/internal/operator/console/");
        OperatorPaths.ResolveReturn(null, consolePresent: false).ShouldBe("/internal/operator/session");
    }

    public static TheoryData<string> RefusedPaths() => [.. Refused];
}
