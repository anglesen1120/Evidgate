using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Operators.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Operators;

internal static class OperatorServiceCollectionExtensions
{
    /// <summary>
    /// Registers platform staff sign-in and sessions. It builds on the Google login, session pepper and
    /// antiforgery registrations, which the module adds first.
    /// </summary>
    internal static IServiceCollection AddOperatorSignIn(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<OperatorAuthOptions>()
            .Bind(configuration.GetSection(OperatorAuthOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<OperatorAuthOptions>, OperatorAuthOptionsSecretPostConfigure>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<OperatorAuthOptions>, OperatorAuthOptionsValidator>());

        services
            .AddHttpClient(OperatorSignIn.HttpClientName)
            .ConfigureGoogleTokenExchange();

        services.TryAddSingleton<OperatorConsole>();
        services.TryAddSingleton<OperatorSessionStore>();
        services.TryAddSingleton<OperatorSessions>();
        services.TryAddSingleton<OperatorSignIn>();
        services.TryAddSingleton<SupportGrantRequests>();
        services.TryAddSingleton<SupportGrantRelinquish>();
        services.TryAddSingleton<ServiceIdentityRevokeAll>();
        services.TryAddSingleton<HostedWorkerAdministration>();
        services.TryAddSingleton<OperatorDataSource>();
        services.TryAddSingleton<SupportGrantAccess>();
        services.TryAddSingleton<OrganizationDirectory>();
        services.TryAddSingleton<IPlatformSecretProtector, PlatformSecretProtector>();
        services.TryAddSingleton<PlatformSettingsStore>();
        services.TryAddSingleton<PlatformSettingsAdministration>();

        return services;
    }
}
