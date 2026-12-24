using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Login.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Identity.IntegrationTests.MagicLink.Defaults;

/// <summary>The real default read, with one read that can be held open while something else commits.</summary>
internal sealed class ParkedSignInDefaults(IOrganizationSignInDefaults inner, ParkedSignInDefaults.Gate gate)
    : IOrganizationSignInDefaults
{
    public async ValueTask<bool> MagicLinkEnabledAsync(CancellationToken cancellationToken)
    {
        var value = await inner.MagicLinkEnabledAsync(cancellationToken);
        await gate.PassAsync(cancellationToken);
        return value;
    }

    internal sealed class Gate : IDisposable
    {
        private readonly SemaphoreSlim _parked = new(0);
        private readonly SemaphoreSlim _released = new(0);
        private int _armed;

        internal Task<bool> WaitUntilParkedAsync(CancellationToken cancellationToken) =>
            _parked.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        internal void ParkNextRead() => Interlocked.Exchange(ref _armed, 1);

        internal void Release() => _released.Release();

        public void Dispose()
        {
            _parked.Dispose();
            _released.Dispose();
        }

        internal void Wrap(IServiceCollection services)
        {
            services.RemoveAll<IOrganizationSignInDefaults>();
            services.AddSingleton<IOrganizationSignInDefaults>(provider => new ParkedSignInDefaults(
                new OrganizationSignInDefaults(provider.GetRequiredService<IPlatformSettings>()), this));
        }

        internal async Task PassAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _parked.Release();
                await _released.WaitAsync(cancellationToken);
            }
        }
    }
}
