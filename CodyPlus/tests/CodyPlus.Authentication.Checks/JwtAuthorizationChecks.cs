using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

internal static class JwtAuthorizationChecks
{
    public static async Task CheckRejectedTokensAsync(HttpClient http, string route, string key,
        string issuer, string audience, Func<int> serviceCalls)
    {
        var now = DateTime.UtcNow;
        string Token(string? signingKey = null, string? tokenIssuer = null, string? tokenAudience = null,
            DateTime? notBefore = null, DateTime? expires = null, string algorithm = SecurityAlgorithms.HmacSha256)
        {
            return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer: tokenIssuer ?? issuer, audience: tokenAudience ?? audience,
                claims: [new Claim("sub", "student-a"), new Claim("role", "User")],
                notBefore: notBefore ?? now.AddMinutes(-10), expires: expires ?? now.AddMinutes(10),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(
                    Convert.FromBase64String(signingKey ?? key)), algorithm)));
        }

        var parts = Token().Split('.');
        var signature = Base64UrlEncoder.DecodeBytes(parts[2]);
        signature[0] ^= 1;
        parts[2] = Base64UrlEncoder.Encode(signature);
        var cases = new (string Name, string? Token)[]
        {
            ("missing token", null), ("malformed token", "not-a-jwt"),
            ("tampered signature", string.Join('.', parts)),
            ("wrong key", Token(signingKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)))),
            ("wrong issuer", Token(tokenIssuer: "untrusted-issuer")),
            ("wrong audience", Token(tokenAudience: "untrusted-audience")),
            ("expired beyond clock skew", Token(expires: now.AddMinutes(-2))),
            ("future nbf beyond clock skew", Token(notBefore: now.AddMinutes(5))),
            ("disallowed HS384 algorithm", Token(algorithm: SecurityAlgorithms.HmacSha384))
        };
        foreach (var item in cases)
        {
            var before = serviceCalls();
            using var request = new HttpRequestMessage(HttpMethod.Get, route);
            if (item.Token != null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", item.Token);
            }
            using var response = await http.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Unauthorized || serviceCalls() != before)
            {
                throw new Exception($"FAIL JWT: {item.Name}; expected 401 with no service call.");
            }
            Console.WriteLine($"PASS JWT: {item.Name} returns 401 without invoking service.");
        }
    }
}
