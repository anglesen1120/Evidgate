namespace Evidgate.Api.Ingress;

/// <summary>Marks an anonymous route that has no limiter of its own, so it spends the per-address budget.</summary>
internal sealed class AnonymousBudgetMetadata
{
    public static readonly AnonymousBudgetMetadata Instance = new();
}

/// <summary>The per-address budget of the marked anonymous routes. No other route is touched here.</summary>
internal sealed class AnonymousBudgetMiddleware(RequestDelegate next, IngressLimiter limiter)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.GetEndpoint()?.Metadata.GetMetadata<AnonymousBudgetMetadata>() is not null
            && limiter.Refuse(IngressPolicy.Anonymous, IngressAdmission.AddressOf(limiter, context)) is { } refusal
                ? IngressAdmission.WriteRefusalAsync(context, refusal)
                : next(context);
    }
}
