using System.Globalization;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>A site a project declared for the hosted runner: https, a lower-case ASCII host name and a port.</summary>
/// <param name="Host">The host name, lower case, punycode for an international name.</param>
/// <param name="Port">The port; 443 when the declaration named none.</param>
internal sealed record HostedOrigin(string Host, int Port)
{
    internal const int DefaultPort = 443;

    /// <summary>Live origins a project may declare.</summary>
    internal const int MaxPerProject = 10;

    /// <summary>The one written form, as a job document carries it: the port is left out when it is 443.</summary>
    internal string Render() =>
        Port == DefaultPort ? $"https://{Host}" : $"https://{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";
}
