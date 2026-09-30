using System.Net;

namespace CodyPlus.BLL.Services.Email.Templates;

public static class PasswordResetCodeTemplate
{
    public static string Render(string fullName, string code)
    {
        var name = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "there" : fullName);
        return CodyPlusEmailLayout.Render("Reset your CodyPlus password", $$"""
            <h1 style="margin:0 0 20px;font-size:26px;line-height:1.3;">Reset your password</h1>
            <p>Hello {{name}},</p>
            <p>We received a request to reset your CodyPlus password.</p>
            <p>Enter this verification code in CodyPlus:</p>
            <div style="margin:28px 0;padding:22px;background:#eef2ff;border-radius:8px;text-align:center;color:#243b75;font-size:32px;font-weight:bold;letter-spacing:8px;">{{WebUtility.HtmlEncode(code)}}</div>
            <p style="color:#667085;font-size:14px;">This code expires in 10 minutes.</p>
            <p style="color:#667085;font-size:14px;">If you did not request a password reset, you can ignore this email.</p>
            """);
    }
}
