using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;

internal static class ResendConfirmationChecks
{
    public static async Task RunAsync(HttpClient http, CapturedEmail mail, IServiceProvider services)
    {
        const string route = "/api/auth/resend-confirmation-email";
        async Task InScope(Func<IServiceProvider, Task> action)
        {
            await using var scope = services.CreateAsyncScope();
            await action(scope.ServiceProvider);
        }
        var unconfirmedId = "";
        await InScope(async provider =>
        {
            var manager = provider.GetRequiredService<UserManager<ApplicationUser>>();
            foreach (var email in new[] { "resend@example.invalid", "resend-failure@example.invalid", "resend-race@example.invalid" })
            {
                var user = new ApplicationUser { UserName = email, Email = email, FullName = "Resend Test" };
                Check((await manager.CreateAsync(user)).Succeeded, "fixture creation");
                if (email == "resend@example.invalid") unconfirmedId = user.Id;
            }
        });
        var before = mail.Count;
        var eligible = await http.PostAsJsonAsync(route, new { email = "resend@example.invalid" });
        var generic = await eligible.Content.ReadAsStringAsync();
        Check(eligible.StatusCode == HttpStatusCode.OK && mail.Count == before + 1
            && eligible.Headers.CacheControl?.NoStore == true, "eligible sends email with generic 200");
        var body = JsonSerializer.Deserialize<JsonElement>(generic);
        Check(body.GetProperty("code").GetString() == "CONFIRMATION_EMAIL_REQUESTED"
            && body.EnumerateObject().Count() == 2 && !generic.Contains("token="), "no token/link/delivery flag exposed");

        var emailBody = mail.Body;
        // Verify the reused link works through the real Identity confirmation flow.
        var link = WebUtility.HtmlDecode(Regex.Match(emailBody, "href=\"([^\"]+)\"").Groups[1].Value);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link).Query);
        Check(query["userId"] == unconfirmedId && !string.IsNullOrEmpty(query["token"]), "existing confirmation URL format");
        before = mail.Count;
        var repeat = await http.PostAsJsonAsync(route, new { email = "RESEND@EXAMPLE.INVALID" });
        Check(repeat.StatusCode == HttpStatusCode.OK && await repeat.Content.ReadAsStringAsync() == generic
            && mail.Count == before, "normalized-address cooldown suppresses repeat");
        var confirmedResponse = await http.GetAsync(new Uri(link).PathAndQuery);
        Check(confirmedResponse.StatusCode == HttpStatusCode.OK, "new link confirms via existing HTML endpoint");

        foreach (var email in new[] { "missing@example.invalid", "admin@example.invalid" })
        {
            var response = await http.PostAsJsonAsync(route, new { email });
            Check(response.StatusCode == HttpStatusCode.OK && await response.Content.ReadAsStringAsync() == generic
                && mail.Count == before, "unknown/confirmed users get identical response without email");
        }
        mail.Fail = true;
        var failure = await http.PostAsJsonAsync(route, new { email = "resend-failure@example.invalid" });
        mail.Fail = false;
        Check(failure.StatusCode == HttpStatusCode.OK && await failure.Content.ReadAsStringAsync() == generic
            && mail.Count == before, "delivery failure stays generic");
        await InScope(provider => provider.GetRequiredService<IAuthenticationService>()
            .ResendConfirmationEmailAsync("resend-failure@example.invalid"));
        Check(mail.Count == before, "delivery failure retains cooldown");

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => InScope(provider =>
            provider.GetRequiredService<IAuthenticationService>().ResendConfirmationEmailAsync("resend-race@example.invalid"))));
        Check(mail.Count == before + 1, "concurrent resend requests send at most one email");

        foreach (var payload in new object[] { new { }, new { email = "not-an-email" }, new { email = new string('a', 257) + "@example.invalid" } })
        {
            Check((await http.PostAsJsonAsync(route, payload)).StatusCode == HttpStatusCode.BadRequest, "request validation 400");
        }
        HttpResponseMessage limited = null!;
        for (var index = 0; index < 12; index++)
        {
            limited = await http.PostAsJsonAsync(route, new { email = "limit@example.invalid" });
            if (limited.StatusCode == HttpStatusCode.TooManyRequests) break;
        }
        Check(limited.StatusCode == HttpStatusCode.TooManyRequests, "separate per-IP limiter 429");
        Console.WriteLine("PASS: Resend confirmation: eligible, unknown, confirmed, cooldown/case normalization, concurrent sends, working confirmation link, validation, safe delivery failures and rate limiting.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAIL: Resend confirmation: " + message);
        }
    }
}
