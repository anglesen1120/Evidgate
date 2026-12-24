using Evidgate.Modules.Notifications.Contracts;

namespace Evidgate.Modules.Notifications.Templates;

/// <summary>The Vietnamese words of each template. No remote resource, no script, no tracking.</summary>
internal static class VietnameseCopy
{
    internal static TemplateCopy For(string template) => template switch
    {
        NotificationTemplates.Invite => Invite,
        NotificationTemplates.SignInLink => SignInLink,
        NotificationTemplates.SupportGrant => SupportGrant,
        NotificationTemplates.SupportGrantRequested => SupportGrantRequested,
        NotificationTemplates.SupportGrantExpired => SupportGrantExpired,
        NotificationTemplates.QuotaWarning => QuotaWarning,
        _ => throw new ArgumentException("unknown notification template", nameof(template)),
    };

    private static readonly TemplateCopy Invite = new(
        "Lời mời tham gia {organization_name} trên Evidgate",
        """
        Xin chào,

        Bạn được mời tham gia tổ chức {organization_name} trên Evidgate.

        Mở liên kết bên dưới để chấp nhận lời mời. Liên kết chỉ dùng được một lần và có hiệu lực đến {expires_at}:

        {link}

        Nếu bạn không chờ một lời mời, hãy bỏ qua email này.
        """,
        """
        <p>Xin chào,</p>
        <p>Bạn được mời tham gia tổ chức {organization_name} trên Evidgate.</p>
        <p>Mở liên kết bên dưới để chấp nhận lời mời. Liên kết chỉ dùng được một lần và có hiệu lực đến {expires_at}:</p>
        <p><a href="{link}">{link}</a></p>
        <p>Nếu bạn không chờ một lời mời, hãy bỏ qua email này.</p>
        """);

    private static readonly TemplateCopy SignInLink = new(
        "Liên kết đăng nhập Evidgate của bạn",
        """
        Xin chào,

        Mở liên kết bên dưới để đăng nhập Evidgate. Liên kết chỉ dùng được một lần, hết hạn sau ít phút và chỉ mở được trong trình duyệt nơi bạn đã yêu cầu:

        {link}

        Nếu bạn không yêu cầu đăng nhập, hãy bỏ qua email này.
        """,
        """
        <p>Xin chào,</p>
        <p>Mở liên kết bên dưới để đăng nhập Evidgate. Liên kết chỉ dùng được một lần, hết hạn sau ít phút và chỉ mở được trong trình duyệt nơi bạn đã yêu cầu:</p>
        <p><a href="{link}">{link}</a></p>
        <p>Nếu bạn không yêu cầu đăng nhập, hãy bỏ qua email này.</p>
        """);

    private static readonly TemplateCopy SupportGrant = new(
        "Quyền truy cập hỗ trợ cho {organization_name} trên Evidgate",
        """
        Xin chào,

        Evidgate đã được cấp quyền truy cập hỗ trợ vào tổ chức {organization_name}. Quyền này có hiệu lực đến {expires_at}.

        Quản trị viên của tổ chức có thể thu hồi quyền truy cập sớm hơn.
        """,
        """
        <p>Xin chào,</p>
        <p>Evidgate đã được cấp quyền truy cập hỗ trợ vào tổ chức {organization_name}. Quyền này có hiệu lực đến {expires_at}.</p>
        <p>Quản trị viên của tổ chức có thể thu hồi quyền truy cập sớm hơn.</p>
        """);

    private static readonly TemplateCopy SupportGrantRequested = new(
        "Yêu cầu quyền truy cập hỗ trợ cho {organization_name} trên Evidgate",
        """
        Xin chào,

        Bộ phận hỗ trợ Evidgate đã yêu cầu quyền truy cập tạm thời vào tổ chức {organization_name}.

        {scopes}

        Yêu cầu có hiệu lực đến {expires_at}. Quản trị viên của tổ chức có thể phê duyệt hoặc bỏ qua yêu cầu này trong Evidgate.

        Nếu yêu cầu không được phê duyệt trong Evidgate, quyền truy cập sẽ không được cấp.
        """,
        """
        <p>Xin chào,</p>
        <p>Bộ phận hỗ trợ Evidgate đã yêu cầu quyền truy cập tạm thời vào tổ chức {organization_name}.</p>
        <p>{scopes}</p>
        <p>Yêu cầu có hiệu lực đến {expires_at}. Quản trị viên của tổ chức có thể phê duyệt hoặc bỏ qua yêu cầu này trong Evidgate.</p>
        <p>Nếu yêu cầu không được phê duyệt trong Evidgate, quyền truy cập sẽ không được cấp.</p>
        """);

    private static readonly TemplateCopy SupportGrantExpired = new(
        "Quyền truy cập hỗ trợ cho {organization_name} trên Evidgate đã hết hạn",
        """
        Xin chào,

        Quyền truy cập hỗ trợ tạm thời vào tổ chức {organization_name} có hiệu lực đến {expires_at} và đã hết hạn.
        """,
        """
        <p>Xin chào,</p>
        <p>Quyền truy cập hỗ trợ tạm thời vào tổ chức {organization_name} có hiệu lực đến {expires_at} và đã hết hạn.</p>
        """);

    private static readonly TemplateCopy QuotaWarning = new(
        "Cảnh báo hạn mức của {organization_name} trên Evidgate",
        """
        Xin chào,

        Tổ chức {organization_name} có cảnh báo hạn mức: hạn mức {metric} của tổ chức hoặc của một trong các dự án của tổ chức đã được sử dụng {used_percent}% trong kỳ {period}.

        Hãy xem lại mức sử dụng trong Evidgate trước khi đạt giới hạn.
        """,
        """
        <p>Xin chào,</p>
        <p>Tổ chức {organization_name} có cảnh báo hạn mức: hạn mức {metric} của tổ chức hoặc của một trong các dự án của tổ chức đã được sử dụng {used_percent}% trong kỳ {period}.</p>
        <p>Hãy xem lại mức sử dụng trong Evidgate trước khi đạt giới hạn.</p>
        """);
}
