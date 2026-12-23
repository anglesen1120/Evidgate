using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Evidgate.Modules.Notifications.Email;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink;

/// <summary>
/// Dispatcher unit checks without a database: a full queue drops the newest message and counts it, shutdown drains
/// within its bound and drops the rest, a send timeout counts failed, and Post returns at once for an empty, a full
/// and a failing queue. Also checks the mailer's availability gates.
/// </summary>
public sealed class MagicLinkMailDispatcherTests(ITestOutputHelper output)
{
    private const string Link = "https://app.evidgate.test/sign-in/magic#t=" + "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Fact]
    public async Task Post_EmptyFullAndFailingQueue_ReturnsImmediately_AndPrintsTheNumbers()
    {
        var message = new MagicLinkMail("member@example.test", "en", Link);
        var mailer = new ScriptedSignInLinkMailer { Mode = MailerMode.Throw };
        using var services = Services(mailer);
        var clock = new FakeTimeProvider();
        using var dispatcher = new MagicLinkMailDispatcher(
            services,
            clock,
            NullLogger<MagicLinkMailDispatcher>.Instance);

        // Empty queue: the first message goes in without waiting for any sender.
        var emptyElapsed = Measure(() => dispatcher.Post(message));

        // Full queue: fill the bounded queue, then one more; the newest is dropped at once.
        for (var index = 1; index < MagicLinkMailDispatcher.QueueCapacity; index++)
        {
            dispatcher.Post(message);
        }

        var fullElapsed = Measure(() => dispatcher.Post(message));

        // Failing sender: the background sender throws for every message and Post still returns at once.
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);
        var failingElapsed = Measure(() => dispatcher.Post(message));

        output.WriteLine(
            $"Post durations: empty={emptyElapsed.TotalMilliseconds:F3} ms, "
            + $"full={fullElapsed.TotalMilliseconds:F3} ms, failing={failingElapsed.TotalMilliseconds:F3} ms");

        emptyElapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
        fullElapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
        failingElapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));

        await StopByDroppingAsync(dispatcher, clock);
    }

    [Fact]
    public async Task FullQueue_DropsNewestAndCountsDropped()
    {
        var mailer = new ScriptedSignInLinkMailer { Mode = MailerMode.Block };
        using var services = Services(mailer);
        var clock = new FakeTimeProvider();
        using var metrics = new MailMetricListener();
        using var dispatcher = new MagicLinkMailDispatcher(
            services,
            clock,
            NullLogger<MagicLinkMailDispatcher>.Instance);
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);

        var message = new MagicLinkMail("member@example.test", "en", Link);
        for (var index = 0; index < MagicLinkMailDispatcher.SenderCount; index++)
        {
            dispatcher.Post(message);
        }

        await mailer.AllBlocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        for (var index = 0; index < MagicLinkMailDispatcher.QueueCapacity; index++)
        {
            dispatcher.Post(message);
        }

        var before = metrics.Count("dropped");
        dispatcher.Post(message);

        metrics.Count("dropped").ShouldBeGreaterThan(before, "the newest message was dropped at once");
        await metrics.WaitForCountAsync("dropped", before + 1, TestContext.Current.CancellationToken);

        await StopByDroppingAsync(dispatcher, clock);
    }

    [Fact]
    public async Task Shutdown_DrainsQueuedMailBeforeStopping()
    {
        var mailer = new ScriptedSignInLinkMailer { Mode = MailerMode.Sent };
        using var services = Services(mailer);
        var clock = new FakeTimeProvider();
        using var metrics = new MailMetricListener();
        using var dispatcher = new MagicLinkMailDispatcher(
            services,
            clock,
            NullLogger<MagicLinkMailDispatcher>.Instance);
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);

        for (var index = 0; index < 6; index++)
        {
            dispatcher.Post(new MagicLinkMail($"member{index}@example.test", "en", Link));
        }

        await dispatcher.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        mailer.SentCount.ShouldBe(6);
        metrics.Count("sent").ShouldBeGreaterThanOrEqualTo(6);
    }

    [Fact]
    public async Task Shutdown_WhenSendHangs_DropsAfterTheDrainBound()
    {
        var mailer = new ScriptedSignInLinkMailer { Mode = MailerMode.Block };
        using var services = Services(mailer);
        var clock = new FakeTimeProvider();
        using var metrics = new MailMetricListener();
        using var dispatcher = new MagicLinkMailDispatcher(
            services,
            clock,
            NullLogger<MagicLinkMailDispatcher>.Instance);
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);

        dispatcher.Post(new MagicLinkMail("member@example.test", "en", Link));
        await mailer.FirstBlocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var before = metrics.Count("dropped");

        var stopping = dispatcher.StopAsync(TestContext.Current.CancellationToken);
        for (var attempt = 0; attempt < 200 && !stopping.IsCompleted; attempt++)
        {
            clock.Advance(MagicLinkMailDispatcher.DrainTimeout);
            await Task.Yield();
        }

        await stopping.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await metrics.WaitForCountAsync("dropped", before + 1, TestContext.Current.CancellationToken);
        mailer.SentCount.ShouldBe(0);
    }

    [Fact]
    public async Task SendTimeout_CountsFailed()
    {
        var mailer = new ScriptedSignInLinkMailer { Mode = MailerMode.Block };
        using var services = Services(mailer);
        var clock = new FakeTimeProvider();
        using var metrics = new MailMetricListener();
        using var dispatcher = new MagicLinkMailDispatcher(
            services,
            clock,
            NullLogger<MagicLinkMailDispatcher>.Instance);
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);

        dispatcher.Post(new MagicLinkMail("member@example.test", "en", Link));
        await mailer.FirstBlocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var before = metrics.Count("failed");

        clock.Advance(MagicLinkMailDispatcher.SendTimeout);

        await metrics.WaitForCountAsync("failed", before + 1, TestContext.Current.CancellationToken);

        await StopByDroppingAsync(dispatcher, clock);
    }

    [Fact]
    public async Task ScriptedOutcomes_CountSentSuppressedAndFailed()
    {
        var mailer = new ScriptedSignInLinkMailer { Mode = MailerMode.Outcomes };
        using var services = Services(mailer);
        var clock = new FakeTimeProvider();
        using var metrics = new MailMetricListener();
        using var dispatcher = new MagicLinkMailDispatcher(
            services,
            clock,
            NullLogger<MagicLinkMailDispatcher>.Instance);
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);

        var sentBefore = metrics.Count("sent");
        var suppressedBefore = metrics.Count("suppressed");
        var failedBefore = metrics.Count("failed");
        dispatcher.Post(new MagicLinkMail("sent@example.test", "en", Link));
        dispatcher.Post(new MagicLinkMail("suppressed@example.test", "en", Link));
        dispatcher.Post(new MagicLinkMail("failed@example.test", "en", Link));

        await metrics.WaitForCountAsync("sent", sentBefore + 1, TestContext.Current.CancellationToken);
        await metrics.WaitForCountAsync("suppressed", suppressedBefore + 1, TestContext.Current.CancellationToken);
        await metrics.WaitForCountAsync("failed", failedBefore + 1, TestContext.Current.CancellationToken);

        await StopByDroppingAsync(dispatcher, clock);
    }

    [Fact]
    public async Task Mailer_IsUnavailable_WithoutMailPepperOrProviderKey()
    {
        using var dataSource = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Username=unused;Database=unused;Timeout=1").Build();
        using var scopes = new ServiceCollection().BuildServiceProvider();
        var pepper = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        (await IsAvailable(dataSource, scopes, new NotificationOptions { EmailEnabled = false, SuppressionPepper = pepper }, "Development", "re_key"))
            .ShouldBeFalse("mail off");
        (await IsAvailable(dataSource, scopes, new NotificationOptions { EmailEnabled = true }, "Development", "re_key"))
            .ShouldBeFalse("no suppression pepper");
        (await IsAvailable(dataSource, scopes, new NotificationOptions { EmailEnabled = true, SuppressionPepper = pepper }, "Development", null))
            .ShouldBeTrue("development uses the capture sender");
        (await IsAvailable(dataSource, scopes, new NotificationOptions { EmailEnabled = true, SuppressionPepper = pepper }, "Production", null))
            .ShouldBeFalse("production without the Resend key");
        (await IsAvailable(dataSource, scopes, new NotificationOptions { EmailEnabled = true, SuppressionPepper = pepper }, "Production", "re_key"))
            .ShouldBeTrue("production with the Resend key");

        string? key = null;
        var options = Options.Create(new NotificationOptions { EmailEnabled = true, SuppressionPepper = pepper });
        var secrets = new EnvironmentSecretProvider(name => name == SecretNames.ResendApiKey ? key : null);
        var mailer = new SignInLinkMailer(
            options,
            scopes.GetRequiredService<IServiceScopeFactory>(),
            new EmailSuppressions(options, dataSource),
            new DeploymentMailSenderResolver(options, secrets, new NamedEnvironment("Production")));
        (await mailer.IsAvailableAsync(TestContext.Current.CancellationToken)).ShouldBeFalse("no key yet");
        key = "re_key";
        (await mailer.IsAvailableAsync(TestContext.Current.CancellationToken))
            .ShouldBeTrue("the key is read at each check, not at construction");
    }

    private static async Task<bool> IsAvailable(
        NpgsqlDataSource dataSource,
        IServiceProvider scopes,
        NotificationOptions options,
        string environment,
        string? resendKey)
    {
        var secrets = new EnvironmentSecretProvider(name => name == SecretNames.ResendApiKey ? resendKey : null);
        var mailer = new SignInLinkMailer(
            Options.Create(options),
            scopes.GetRequiredService<IServiceScopeFactory>(),
            new EmailSuppressions(Options.Create(options), dataSource),
            new DeploymentMailSenderResolver(Options.Create(options), secrets, new NamedEnvironment(environment)));

        return await mailer.IsAvailableAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Stops a dispatcher whose workers are blocked: advances past the drain bound if the stop waits.</summary>
    private static async Task StopByDroppingAsync(MagicLinkMailDispatcher dispatcher, FakeTimeProvider clock)
    {
        var stopping = dispatcher.StopAsync(TestContext.Current.CancellationToken);
        for (var attempt = 0; attempt < 200 && !stopping.IsCompleted; attempt++)
        {
            clock.Advance(MagicLinkMailDispatcher.DrainTimeout);
            await Task.Yield();
        }

        await stopping.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private static ServiceProvider Services(ISignInLinkMailer mailer) =>
        new ServiceCollection().AddSingleton(mailer).BuildServiceProvider();

    private static TimeSpan Measure(Action action)
    {
        var started = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(started);
    }

    private enum MailerMode
    {
        Sent,
        Throw,
        Block,
        Outcomes,
    }

    private sealed class ScriptedSignInLinkMailer : ISignInLinkMailer
    {
        private int _blocked;
        private int _sent;

        public MailerMode Mode { get; init; } = MailerMode.Sent;

        public TaskCompletionSource FirstBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AllBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int SentCount => Volatile.Read(ref _sent);

        public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);

        public async Task<SignInLinkMailOutcome> SendAsync(
            string recipient,
            string locale,
            Uri link,
            CancellationToken cancellationToken)
        {
            switch (Mode)
            {
                case MailerMode.Throw:
                    await Task.Yield();
                    throw new InvalidOperationException("provider failed");
                case MailerMode.Block:
                    var blocked = Interlocked.Increment(ref _blocked);
                    if (blocked >= 1)
                    {
                        FirstBlocked.TrySetResult();
                    }

                    if (blocked >= MagicLinkMailDispatcher.SenderCount)
                    {
                        AllBlocked.TrySetResult();
                    }

                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                    return SignInLinkMailOutcome.Sent;
                case MailerMode.Outcomes:
                    if (recipient.StartsWith("sent", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref _sent);
                        return SignInLinkMailOutcome.Sent;
                    }

                    if (recipient.StartsWith("suppressed", StringComparison.Ordinal))
                    {
                        return SignInLinkMailOutcome.Suppressed;
                    }

                    return SignInLinkMailOutcome.Failed;
                default:
                    Interlocked.Increment(ref _sent);
                    return SignInLinkMailOutcome.Sent;
            }
        }
    }

    private sealed class MailMetricListener : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<string> _results = new();

        public MailMetricListener()
        {
            _listener.InstrumentPublished = (instrument, meter) =>
            {
                if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                    && instrument.Name == EvidgateTelemetry.MagicLinkMailMetricName)
                {
                    meter.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "result")
                    {
                        _results.Enqueue(tag.Value?.ToString() ?? string.Empty);
                    }
                }
            });
            _listener.Start();
        }

        public int Count(string result) => _results.Count(item => item == result);

        public async Task WaitForCountAsync(string result, int atLeast, CancellationToken cancellationToken)
        {
            var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 10d);
            while (Count(result) < atLeast)
            {
                if (Stopwatch.GetTimestamp() > deadline)
                {
                    throw new TimeoutException($"the metric never reached {result} >= {atLeast}");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class NamedEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Identity.IntegrationTests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
