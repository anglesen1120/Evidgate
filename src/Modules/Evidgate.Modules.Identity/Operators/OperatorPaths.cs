using System.Buffers;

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

    /// <summary>The operator console's own pages and files; a sign-in may return the browser to a path below it.</summary>
    internal const string Console = Prefix + "/console";

    /// <summary>The console's home, the default return of a sign-in when the console is served.</summary>
    internal const string ConsoleHome = Console + "/";

    /// <summary>The longest console path a sign-in return accepts.</summary>
    private const int MaxReturnLength = 200;

    /// <summary>The only characters a console return path may hold: no scheme, authority, escape or dot segment can form.</summary>
    private static readonly SearchValues<char> ReturnCharacters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-/");

    /// <summary>The other places a sign-in may return the browser to.</summary>
    private static readonly string[] ReturnPaths = [Session, Prefix + "/"];

    /// <summary>
    /// The listed path or console path equal to <paramref name="requested"/>; otherwise the console home when the
    /// console is served, else the session path.
    /// </summary>
    internal static string ResolveReturn(string? requested, bool consolePresent) =>
        Array.Find(ReturnPaths, path => string.Equals(path, requested, StringComparison.Ordinal))
        ?? (IsConsoleReturn(requested) ? requested : null)
        ?? (consolePresent ? ConsoleHome : Session);

    /// <summary>True for an ordinal console path of letters, digits, <c>_</c>, <c>-</c> and single <c>/</c>.</summary>
    internal static bool IsConsoleReturn(string? requested) =>
        requested is { Length: <= MaxReturnLength }
        && requested.StartsWith(ConsoleHome, StringComparison.Ordinal)
        && !requested.AsSpan().ContainsAnyExcept(ReturnCharacters)
        && !requested.Contains("//", StringComparison.Ordinal);
}
