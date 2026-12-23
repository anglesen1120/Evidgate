using Microsoft.Extensions.DependencyInjection;

namespace Tenancy.IntegrationTests;

internal static class ServiceDescriptorActivation
{
    /// <summary>
    /// Builds what a registration would resolve to, whatever its kind (instance, factory or type), so a test can
    /// wrap the host's own service after removing the registration.
    /// </summary>
    public static object Activate(this ServiceDescriptor descriptor, IServiceProvider provider) =>
        descriptor.ImplementationInstance
        ?? descriptor.ImplementationFactory?.Invoke(provider)
        ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
}
