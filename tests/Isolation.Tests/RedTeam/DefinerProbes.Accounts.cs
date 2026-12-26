namespace Isolation.Tests.RedTeam;

internal static partial class DefinerProbes
{
    private const string ByCookie = "keyed by the caller's own session cookie";
    private const string Unauthenticated = "(unauthenticated,,,,,)";

    private static IReadOnlyList<DefinerProbe> IdentityProbes =>
    [
        new("evidgate_resolve.login_upsert_identity(p_provider text, p_subject text, p_email text, p_display_name text, " +
                "p_user_id uuid, p_identity_id uuid)", "keyed by a subject the identity provider has verified",
            _ => Upsert(NewId().ToString()), [],
            red => Upsert(red.Definers.Platform.ControlSubject)),
        new("evidgate_resolve.login_link_identity_audited(p_cookie_hmacs bytea[], p_now timestamp with time zone, " +
                "p_provider text, p_subject text, p_email text, p_identity_id uuid, p_request_id text, p_trace_id text)", ByCookie,
            red => Link(Guess(), red.Definers.Platform.ControlSubject), Rows("(unauthenticated,)"),
            red => Link(red.Definers.Platform.ControlCookieHmac, NewId().ToString())),
        new("evidgate_resolve.magic_link_consume(p_token_hmac bytea, p_browser_hmac bytea)", BySecret,
            _ => Consume(Guess()), Rows("(gone,)"),
            red => Consume(red.Definers.Platform.Secret)),
        new("evidgate_resolve.magic_link_issue(p_email text, p_email_hmac bytea, p_challenge_id uuid, p_token_hmac bytea, " +
                "p_browser_hmac bytea, p_pepper_version integer, p_limit integer, p_window_seconds integer, " +
                "p_lifetime_seconds integer, p_request_id text, p_trace_id text)", "sends only to the address it is given",
            _ => Issue($"nobody-{NewId():N}@example.test"), Rows("(ineligible,,)"),
            red => Issue(red.Definers.Platform.TwinEmail)),
    ];

    private static IReadOnlyList<DefinerProbe> SessionProbes =>
    [
        new("evidgate_resolve.session_authenticate(p_cookie_hmacs bytea[], p_current_hmac bytea, p_current_version integer, " +
                "p_now timestamp with time zone, p_idle_seconds integer)", ByCookie,
            _ => Authenticate(Guess()), Rows($"(unknown,{Unknown},{Unknown},f,f,f)"),
            red => Authenticate(red.Definers.Platform.ControlCookieHmac)),
        new("evidgate_resolve.session_list(p_cookie_hmacs bytea[], p_now timestamp with time zone)", ByCookie,
            _ => ByHmac("session_list", Guess()), Rows("(,f,,,,,,,unauthenticated)"),
            red => ByHmac("session_list", red.Definers.Platform.ControlCookieHmac)),
        new("evidgate_resolve.user_profile_read(p_cookie_hmacs bytea[], p_now timestamp with time zone)", ByCookie,
            _ => ByHmac("user_profile_read", Guess()), Rows(Unauthenticated),
            red => ByHmac("user_profile_read", red.Definers.Platform.ControlCookieHmac)),
        new("evidgate_resolve.user_profile_update(p_cookie_hmacs bytea[], p_preferred_locale text, p_expected_version integer, " +
                "p_now timestamp with time zone)", ByCookie,
            _ => UpdateProfile(Guess()), Rows(Unauthenticated),
            red => UpdateProfile(red.Definers.Platform.ControlCookieHmac)),
        new("evidgate_resolve.session_revoke_current(p_cookie_hmacs bytea[], p_now timestamp with time zone)", ByCookie,
            _ => ByHmac("session_revoke_current", Guess()), Rows("unauthenticated"),
            red => ByHmac("session_revoke_current", red.Definers.Platform.ControlCookieHmac)),
        new("evidgate_resolve.session_revoke_others(p_cookie_hmacs bytea[], p_keep_current boolean, p_now timestamp with time zone)",
            ByCookie,
            _ => RevokeOthers(Guess()), Rows("(unauthenticated,0)"),
            red => RevokeOthers(red.Definers.Platform.ControlCookieHmac)),
        // The attacker holds its founder's own cookie, and the other organization's session, user and org ids.
        new("evidgate_resolve.session_revoke_one(p_cookie_hmacs bytea[], p_session_id uuid, p_org_id uuid, " +
                "p_now timestamp with time zone, p_request_id text, p_trace_id text)", ByCookie,
            red => RevokeOne(red, red.Definers.Victim.SessionIds[0], red.VictimOrg.Id), Rows("not_found"),
            red => RevokeOne(red, red.Definers.Attacker.SessionIds[1], red.Attacker.Id)),
        new("evidgate_resolve.session_revoke_all_admin(p_cookie_hmacs bytea[], p_target_user_id uuid, p_org_id uuid, " +
                "p_now timestamp with time zone, p_request_id text, p_trace_id text)", ByCookie,
            red => RevokeAllAdmin(red, red.VictimOrg.Admin.UserId, red.VictimOrg.Id), Rows("(not_found,0)"),
            red => RevokeAllAdmin(red, red.Attacker.Members[0].UserId, red.Attacker.Id)),
        new("evidgate_resolve.session_create(p_session_id uuid, p_user_id uuid, p_cookie_hmac bytea, p_pepper_version integer, " +
                "p_ip text, p_user_agent text, p_expires_at timestamp with time zone, p_absolute_expires_at timestamp with time zone, " +
                "p_predecessor_hmacs bytea[], p_now timestamp with time zone)", ByUser,
            _ => Create(NewId()), Rows("(,,unknown_user)"),
            red => Create(red.Definers.Platform.ControlUserId)),
        new("evidgate_resolve.session_rotate(p_old_session_id uuid, p_new_session_id uuid, p_cookie_hmac bytea, " +
                "p_pepper_version integer, p_now timestamp with time zone, p_idle_seconds integer, p_ip text, p_user_agent text)", ById,
            _ => Rotate(NewId()), Rows("(,,,not_live)"),
            red => Rotate(red.Definers.Platform.ControlSessionIds[1])),
        new("evidgate_resolve.session_require_rotation(p_user_id uuid, p_now timestamp with time zone)", ByUser,
            _ => ByUserId("session_require_rotation", NewId()), Rows("0"),
            red => ByUserId("session_require_rotation", red.Definers.Platform.ControlUserId)),
        new("evidgate_resolve.session_revoke_all_for_user(p_user_id uuid, p_now timestamp with time zone)", ByUser,
            _ => ByUserId("session_revoke_all_for_user", NewId()), Rows("0"),
            red => ByUserId("session_revoke_all_for_user", red.Definers.Platform.ControlUserId)),
    ];

    private static DefinerCall Upsert(string subject) => Sql(
        "evidgate_resolve.login_upsert_identity('google', @subject, '', null, @user, @identity)",
        ("subject", subject), ("user", NewId()), ("identity", NewId()));

    private static DefinerCall Link(byte[] cookie, string subject) => Sql(
        $"evidgate_resolve.login_link_identity_audited(@cookies, {Now}, 'google', @subject, null, @identity, null, null)",
        ("cookies", new[] { cookie }), ("subject", subject), ("identity", NewId()));

    private static DefinerCall Consume(byte[] hmac) => Sql("evidgate_resolve.magic_link_consume(@hmac, @hmac)", ("hmac", hmac));

    private static DefinerCall Issue(string email) => Sql(
        "evidgate_resolve.magic_link_issue(@email, @key, @challenge, @token, @browser, 1, 5, 60, 600, null, null)",
        ("email", email), ("key", Guess()), ("challenge", NewId()), ("token", Guess()), ("browser", Guess()));

    private static DefinerCall Authenticate(byte[] cookie) => Sql(
        $"evidgate_resolve.session_authenticate(@cookies, @cookie, 1, {Now}, 3600)", ("cookies", new[] { cookie }), ("cookie", cookie));

    private static DefinerCall ByHmac(string function, byte[] cookie) =>
        Sql($"evidgate_resolve.{function}(@cookies, {Now})", ("cookies", new[] { cookie }));

    private static DefinerCall ByUserId(string function, Guid user) => Sql($"evidgate_resolve.{function}(@user, {Now})", ("user", user));

    private static DefinerCall UpdateProfile(byte[] cookie) =>
        Sql($"evidgate_resolve.user_profile_update(@cookies, 'vi', 1, {Now})", ("cookies", new[] { cookie }));

    private static DefinerCall RevokeOthers(byte[] cookie) =>
        Sql($"evidgate_resolve.session_revoke_others(@cookies, true, {Now})", ("cookies", new[] { cookie }));

    private static DefinerCall RevokeOne(RedTeamFixture red, Guid session, Guid org) => Sql(
        $"evidgate_resolve.session_revoke_one(@cookies, @session, @org, {Now}, null, null)",
        ("cookies", new[] { red.Definers.Attacker.CookieHmac }), ("session", session), ("org", org));

    private static DefinerCall RevokeAllAdmin(RedTeamFixture red, Guid user, Guid org) => Sql(
        $"evidgate_resolve.session_revoke_all_admin(@cookies, @user, @org, {Now}, null, null)",
        ("cookies", new[] { red.Definers.Attacker.CookieHmac }), ("user", user), ("org", org));

    private static DefinerCall Create(Guid user) => Sql(
        $"evidgate_resolve.session_create(@session, @user, @hmac, 1, null, null, {Lifetimes}, null, {Now})",
        ("session", NewId()), ("user", user), ("hmac", Guess()));

    private static DefinerCall Rotate(Guid session) => Sql(
        $"evidgate_resolve.session_rotate(@old, @new, @hmac, 1, {Now}, 3600, null, null)",
        ("old", session), ("new", NewId()), ("hmac", Guess()));
}
