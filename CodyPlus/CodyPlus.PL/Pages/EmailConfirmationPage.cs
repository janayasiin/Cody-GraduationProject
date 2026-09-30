namespace CodyPlus.PL.Pages;

public static class EmailConfirmationPage
{
    public static string Render(bool succeeded)
    {
        var title = succeeded ? "Email verified successfully." : "This verification link is no longer valid.";
        var message = succeeded
            ? "Your CodyPlus account is now active. You can return to CodyPlus and sign in."
            : "The link is invalid or expired.";
        var label = succeeded ? "YOU'RE READY TO LEARN" : "LET'S GET YOU BACK ON TRACK";
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta name="referrer" content="no-referrer">
              <title>CodyPlus | Email verification</title>
              <style>
                * { box-sizing: border-box; }
                body { margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 24px;
                  background: #f3f5fb; color: #18243b; font-family: system-ui, -apple-system, sans-serif; }
                main { width: 100%; max-width: 560px; background: white; border: 1px solid #e1e7f0;
                  border-radius: 20px; overflow: hidden; box-shadow: 0 16px 48px #243b7510; }
                header { padding: 24px 32px; background: #243b75; color: white; font-size: 25px; font-weight: 750; }
                section { padding: 36px 32px; }
                .label { color: #4259d9; font-size: 12px; font-weight: 750; letter-spacing: .1em; }
                h1 { font-size: clamp(25px, 6vw, 32px); line-height: 1.2; margin: 18px 0; }
                p { color: #59667b; line-height: 1.7; font-size: 16px; }
                footer { border-top: 1px solid #e8edf5; padding: 18px 32px; color: #667085; font-size: 13px; }
                @media (max-width: 420px) { section { padding: 28px 22px; } header, footer { padding-left: 22px; padding-right: 22px; } }
              </style>
            </head>
            <body><main>
              <header>CodyPlus</header>
              <section><div class="label">{{label}}</div><h1>{{title}}</h1><p>{{message}}</p></section>
              <footer>Learn. Practice. Grow.</footer>
            </main></body></html>
            """;
    }
}
