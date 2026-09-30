using System.Net;

namespace CodyPlus.BLL.Services.Email.Templates;

public static class EmailConfirmationTemplate
{
    public static string Render(string fullName, string confirmationUrl)
    {
        var name = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "there" : fullName);
        var url = WebUtility.HtmlEncode(confirmationUrl);
        return CodyPlusEmailLayout.Render("Verify your CodyPlus email", $$"""
            <h1 style="margin:0 0 20px;font-size:26px;line-height:1.3;">One last step to get started</h1>
            <p>Hello {{name}},</p>
            <p>Welcome to CodyPlus! Please verify your email address to activate your account and start your learning journey.</p>
            <table role="presentation" cellspacing="0" cellpadding="0" style="margin:28px 0;"><tr><td style="background:#4259d9;border-radius:8px;">
            <a href="{{url}}" style="display:inline-block;padding:14px 28px;color:#ffffff;font-weight:bold;text-decoration:none;">Verify Email</a>
            </td></tr></table>
            <p style="color:#667085;font-size:14px;">This link expires in 24 hours.</p>
            <p style="font-size:14px;">If the button does not work, open this link:</p>
            <p style="word-break:break-all;overflow-wrap:anywhere;font-size:13px;"><a href="{{url}}" style="color:#4259d9;">{{url}}</a></p>
            <p style="color:#667085;font-size:14px;">If you did not create a CodyPlus account, you can safely ignore this email.</p>
            """);
    }
}
