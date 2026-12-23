namespace Evidgate.Modules.Identity.Operators;

/// <summary>The paths of the operator ingress that sign-in depends on.</summary>
internal static class OperatorPaths
{
    /// <summary>Every operator route sits under this prefix.</summary>
    internal const string Prefix = "/internal/operator";

    /// <summary>The sign-in routes; their query carries an authorization code and a state.</summary>
    internal const string AuthPrefix = Prefix + "/auth/";

    internal const string SignInStart = AuthPrefix + "start";

    internal const string Callback = AuthPrefix + "callback";

    internal const string Session = Prefix + "/session";

    internal const string SignOut = Session + "/sign-out";

    /// <summary>The only places a sign-in may return the browser to.</summary>
    private static readonly string[] ReturnPaths = [Session, Prefix + "/"];

    /// <summary>The listed path equal to <paramref name="requested"/>, or the session path.</summary>
    internal static string ResolveReturn(string? requested) =>
        Array.Find(ReturnPaths, path => string.Equals(path, requested, StringComparison.Ordinal)) ?? Session;
}
