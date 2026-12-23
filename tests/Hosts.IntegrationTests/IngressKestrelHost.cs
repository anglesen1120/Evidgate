using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Hosts.IntegrationTests;

/// <summary>
/// The full Api on a real Kestrel socket, bound to an OS-chosen loopback port so raw sockets can reach it and no
/// free-port probe can race. Configured like <see cref="EvidgateApiFactory"/>, with extra settings applied last.
/// </summary>
internal sealed class IngressKestrelHost : IAsyncDisposable
{
    private readonly EvidgateApiFactory _factory;
    private readonly HttpClient _probe;

    private IngressKestrelHost(EvidgateApiFactory factory, HttpClient probe, Uri address)
    {
        _factory = factory;
        _probe = probe;
        Address = address;
    }

    /// <summary>The address Kestrel bound, with the port the OS chose.</summary>
    public Uri Address { get; }

    /// <summary>The loopback host Kestrel listens on.</summary>
    public string Host => Address.Host;

    /// <summary>The bound port.</summary>
    public int Port => Address.Port;

    /// <summary>The app's services, after the server has started.</summary>
    public IServiceProvider Services => _factory.Services;

    /// <summary>Starts the host; settings are the Api's configuration keys, applied after the factory's own.</summary>
    public static async Task<IngressKestrelHost> StartAsync(
        string? connectionString = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new EvidgateApiFactory(connectionString, configureServices: configureServices, extraConfiguration: settings);
        factory.UseKestrel(0);
        try
        {
            // CreateClient starts the server; the bound address is then read from Kestrel's own feature.
            var probe = factory.CreateClient();
            var bound = factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new IngressKestrelHost(factory, probe, new Uri(bound));
        }
        catch
        {
            await factory.DisposeAsync();
            throw;
        }
    }

    /// <summary>A client for ordinary HTTP calls to this host.</summary>
    public HttpClient CreateClient() => _factory.CreateClient();

    /// <summary>Resolves a service from the running app.</summary>
    public T GetRequiredService<T>()
        where T : notnull => _factory.Services.GetRequiredService<T>();

    public async ValueTask DisposeAsync()
    {
        _probe.Dispose();
        await _factory.DisposeAsync();
    }
}
