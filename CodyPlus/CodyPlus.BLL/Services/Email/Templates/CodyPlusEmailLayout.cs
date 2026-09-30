using System.Net;

namespace CodyPlus.BLL.Services.Email.Templates;

// Content must be trusted template HTML. Encode user-supplied values before inserting them.
public static class CodyPlusEmailLayout
{
    public static string Render(string title, string content) => $$"""
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{WebUtility.HtmlEncode(title)}}</title></head>
        <body style="margin:0;padding:0;background:#f3f5fb;font-family:Arial,Helvetica,sans-serif;color:#18243b;">
        <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background:#f3f5fb;">
        <tr><td align="center" style="padding:32px 16px;">
        <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:600px;background:#ffffff;border-radius:16px;">
        <tr><td style="padding:28px 32px;background:#243b75;border-radius:16px 16px 0 0;color:#ffffff;font-size:26px;font-weight:bold;">CodyPlus</td></tr>
        <tr><td style="padding:32px;line-height:1.7;font-size:16px;">{{content}}</td></tr>
        <tr><td style="padding:20px 32px;border-top:1px solid #e8edf5;color:#667085;font-size:13px;">CodyPlus &mdash; Learn. Practice. Grow.</td></tr>
        </table></td></tr></table></body></html>
        """;
}
