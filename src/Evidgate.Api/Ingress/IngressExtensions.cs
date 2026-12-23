using Evidgate.Api.Middleware;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Ingress;

/// <summary>Registers the request budgets and applies the server limits to Kestrel.</summary>
internal static class IngressExtensions
{
    public static IServiceCollection AddIngressLimits(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IngressOptions>().Bind(configuration.GetSection(IngressOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<IngressOptions>, IngressOptionsValidator>();
        services.AddSingleton<IngressLimiter>();

        services.AddOptions<KestrelServerOptions>().Configure<IOptions<IngressOptions>>((kestrel, ingress) =>
        {
            var limits = kestrel.Limits;
            var options = ingress.Value;

            // The host-wide body limit of a route that declares none, applied before a handler reads.
            limits.MaxRequestBodySize = RequestBodyLimitMiddleware.DefaultBodyBytes;
            limits.MaxRequestHeadersTotalSize = options.MaxRequestHeaderBytes;
            limits.MaxRequestHeaderCount = options.MaxRequestHeaderCount;
            limits.RequestHeadersTimeout = TimeSpan.FromSeconds(options.RequestHeadersTimeoutSeconds);
            limits.KeepAliveTimeout = TimeSpan.FromSeconds(options.KeepAliveTimeoutSeconds);

            var rate = new MinDataRate(options.MinDataBytesPerSecond, TimeSpan.FromSeconds(options.MinDataGraceSeconds));
            limits.MinRequestBodyDataRate = rate;
            limits.MinResponseDataRate = rate;
        });

        return services;
    }
}
