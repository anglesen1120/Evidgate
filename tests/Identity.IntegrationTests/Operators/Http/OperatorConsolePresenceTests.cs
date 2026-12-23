using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The console counts as present only with both locale documents and a usable CSP template.</summary>
public sealed class OperatorConsolePresenceTests
{
    private const string Nonce = "AAAAAAAAAAAAAAAAAAAAAA==";

    [Fact]
    public void Complete_directory_is_present_and_writes_the_nonce_into_the_template_and_document()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        var logs = new CapturingLoggerProvider();
        var console = Build(directory.Root, directory.Root, logs);

        console.IsPresent.ShouldBeTrue();
        console.ContentSecurityPolicy(Nonce).ShouldBe(
            OperatorConsoleTestDirectory.Template.Replace("{nonce}", Nonce, StringComparison.Ordinal));
        console.ContentSecurityPolicy(Nonce).ShouldNotContain("{nonce}");

        var vi = console.Document("vi", Nonce);
        vi.ShouldNotBeNull();
        vi.ShouldContain($"ngCspNonce=\"{Nonce}\"");
        vi.ShouldNotContain(OperatorConsole.NoncePlaceholder);
        vi.ShouldContain("<html lang=\"vi\">");
        console.Document("en", Nonce)!.ShouldContain("<html lang=\"en\">");
        console.Document("fr", Nonce).ShouldBeNull();
        logs.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void Missing_locale_document_makes_the_console_absent()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        File.Delete(Path.Combine(directory.Root, "vi", "index.html"));

        var console = Build(directory.Root, directory.Root);

        console.IsPresent.ShouldBeFalse();
        console.LocaleRoot("vi").ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("default-src 'self'; style-src 'self' 'nonce-value'; frame-ancestors 'none'")]
    [InlineData("default-src 'self'; style-src 'self' 'nonce-{nonce}'; frame-ancestors 'self'")]
    [InlineData("default-src 'self'; style-src 'self' 'nonce-{nonce}'; frame-ancestors 'none'\nset-cookie: x=1")]
    public void Missing_or_unusable_template_makes_the_console_absent(string? template)
    {
        using var directory = OperatorConsoleTestDirectory.Create(template);

        var console = Build(directory.Root, directory.Root);

        console.IsPresent.ShouldBeFalse();
    }

    [Fact]
    public void Relative_directory_resolves_against_the_content_root()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        var parent = Path.GetDirectoryName(directory.Root)!;
        var name = Path.GetFileName(directory.Root);

        var console = Build(name, parent);

        console.IsPresent.ShouldBeTrue();
        console.LocaleRoot("en").ShouldBe(Path.Combine(directory.Root, "en"));
    }

    [Fact]
    public void Absent_directory_is_absent_and_logs_exactly_one_warning()
    {
        var missing = Path.Combine(Path.GetTempPath(), "evidgate-missing-console-" + Guid.CreateVersion7().ToString("N"));
        var logs = new CapturingLoggerProvider();

        var console = Build(missing, Path.GetTempPath(), logs);

        console.IsPresent.ShouldBeFalse();
        var warning = logs.Entries.ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.Category.ShouldBe(typeof(OperatorConsole).FullName);
        warning.Message.ShouldContain("not served");
    }

    private static OperatorConsole Build(string configured, string contentRoot, CapturingLoggerProvider? logs = null)
    {
        var logger = logs is null
            ? NullLogger<OperatorConsole>.Instance
            : new LoggerFactory([logs]).CreateLogger<OperatorConsole>();
        return new OperatorConsole(
            Options.Create(new OperatorAuthOptions { ConsoleDirectory = configured }),
            new TestEnvironment(contentRoot),
            logger);
    }

    private sealed class TestEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";

        public string ApplicationName { get; set; } = "Evidgate.Api";

        public string ContentRootPath { get; set; } = contentRoot;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
