using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The fakes of the sender tests: no real network, secret store or provider.</summary>
public sealed partial class ResendEmailSenderTests
{
    private sealed class Rig : IDisposable
    {
        public Rig(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
            string? key = Key, bool enabled = true, string? from = From,
            TimeSpan? clientTimeout = null, TimeSpan? responseReadTimeout = null)
        {
            Handler = new StubHandler(respond);
            Secrets = new StubSecrets(key);
            Http = new HttpClient(Handler) { Timeout = clientTimeout ?? ResendEmailSender.RequestTimeout };
            var options = Options.Create(new NotificationOptions { EmailEnabled = enabled, From = from });
            var resolver = new DeploymentMailSenderResolver(
                options, Secrets, HealingLlmTestConfiguration.Host(Environments.Production));
            Sender = responseReadTimeout is { } read
                ? new ResendEmailSender(Http, resolver, options, Clock, read)
                : new ResendEmailSender(Http, resolver, options, Clock);
        }
        public StubHandler Handler { get; }
        public StubSecrets Secrets { get; }
        public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        public HttpClient Http { get; }
        public ResendEmailSender Sender { get; }
        public void Dispose() => Http.Dispose();
    }

    private sealed class FixedResolver(MailSenderResolution resolution) : IMailSenderResolver
    {
        public Guid? LastPinned { get; private set; }

        public ValueTask<MailSenderResolution> ResolveAsync(Guid? pinnedRevision, CancellationToken cancellationToken)
        {
            LastPinned = pinnedRevision;
            return ValueTask.FromResult(resolution);
        }

        public ValueTask<bool> IsConfiguredAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(resolution.Binding is not null);
    }

    private sealed class NullResolver : IMailSenderResolver
    {
        public ValueTask<MailSenderResolution> ResolveAsync(Guid? pinnedRevision, CancellationToken cancellationToken) =>
            ValueTask.FromResult(MailSenderResolution.Refused("provider_not_configured"));

        public ValueTask<bool> IsConfiguredAsync(CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];
        public int Calls => Requests.Count;
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
            Requests.Add(new RecordedRequest(
                request.Method, request.RequestUri, request.Headers.Authorization?.ToString(),
                key, request.Content?.Headers.ContentType?.ToString(), body));
            return await respond(request, cancellationToken);
        }
    }

    private sealed record RecordedRequest(
        HttpMethod Method, Uri? Uri, string? Authorization, string? IdempotencyKey, string? ContentType, string? Body);

    private sealed class StubSecrets(string? key) : ISecretProvider
    {
        public bool Throw { get; set; }
        public List<string> Names { get; } = [];
        public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
        {
            Names.Add(name);
            if (Throw)
            {
                throw new InvalidOperationException("secret store failed: " + key);
            }

            return ValueTask.FromResult(key);
        }
    }

    private sealed class RecordingLogger : ILogger<CaptureEmailSender>
    {
        public List<(EventId EventId, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((eventId, formatter(state, exception)));
    }

    private sealed class ProbeStream(bool endless) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush()
        {
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!endless)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            cancellationToken.ThrowIfCancellationRequested();
            BytesRead += buffer.Length;
            buffer.Span.Clear();
            return buffer.Length;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ProbeContent(Stream stream) : StreamContent(stream)
    {
        private readonly Stream _probe = stream;

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(_probe);
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_probe);
    }
}
