namespace Evidgate.Modules.Identity.Sessions.Http;

/// <summary>
/// Marks a read that judges the session cookie without the tenant filter, so the host counts a refused cookie
/// there too.
/// </summary>
internal sealed class SessionLookupMetadata
{
    public static readonly SessionLookupMetadata Instance = new();
}
