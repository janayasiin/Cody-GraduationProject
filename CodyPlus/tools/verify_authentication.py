"""Development integration checks. Requires the HTTPS API and sqlcmd on PATH.

Creates one test student at an email address supplied by the operator, then waits
for the operator to click the confirmation email. Expires only a token belonging to that
student to test expiry; never changes Admin credentials or Identity roles.
Reads Admin credentials/JWT key from User Secrets in memory, never prints them.
Uses only Python's standard library. Tokens are never written to disk.
"""
import base64
import argparse
import concurrent.futures
import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import ssl
import subprocess
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
from http.cookies import SimpleCookie

ROOT = Path(__file__).resolve().parents[1]
BASE = "https://localhost:7219"
COOKIE = "codyplus_refresh_token"
CSRF_COOKIE = "__Host-codyplus_csrf"
csrf_cookie = ""
csrf_token = ""
# Only for the localhost development certificate in this verification script.
TLS = ssl._create_unverified_context()


def sql(query):
    result = subprocess.run(
        ["sqlcmd", "-S", r"(localdb)\MSSQLLocalDB", "-d", "CodyPlusDb", "-E", "-C", "-b",
         "-h", "-1", "-W", "-Q", "SET NOCOUNT ON; " + query], capture_output=True, text=True)
    if result.returncode:
        raise RuntimeError("Database verification query failed; output suppressed.")
    return result.stdout.strip()


def call(path, body=None, token=None, cookie=None, method="POST"):
    headers = {}
    if body is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = "Bearer " + token
    if cookie:
        headers["Cookie"] = COOKIE + "=" + cookie
    if csrf_cookie:
        headers["Cookie"] = (headers.get("Cookie", "") + "; " if "Cookie" in headers else "") + CSRF_COOKIE + "=" + csrf_cookie
    if method == "POST" and path in ["/api/auth/login", "/api/auth/refresh", "/api/auth/logout"]:
        headers["X-CSRF-TOKEN"] = csrf_token
    request = urllib.request.Request(BASE + path, data=json.dumps(body).encode() if body is not None else None,
                                     headers=headers, method=method)
    try:
        response = urllib.request.urlopen(request, context=TLS, timeout=30)
    except urllib.error.HTTPError as error:
        response = error
    content = response.read().decode()
    data = json.loads(content) if content and "json" in response.headers.get("Content-Type", "") else content
    return response.status, data, response.headers


def expect(label, response, status):
    assert response[0] == status, f"{label}: expected {status}, got {response[0]} (body suppressed)"
    print(f"PASS {label}: {status}")
    return response


def refresh_cookie(headers):
    cookies = SimpleCookie()
    cookies.load(headers.get("Set-Cookie", ""))
    value = cookies[COOKIE]
    assert value["httponly"] and value["secure"] and value["samesite"].lower() == "none"
    assert value["path"] == "/api/auth" and value["expires"]
    return value.value


def safe_session(data):
    assert set(data) == {"accessToken", "expiresAt", "user"}
    assert set(data["user"]) == {"id", "fullName", "email", "roles"}
    assert data["accessToken"] and data["expiresAt"]


def fingerprint():
    return sql("SELECT CONVERT(varchar(64), HASHBYTES('SHA2_256', (SELECT u.*, ur.RoleId "
               "FROM dbo.Users u JOIN dbo.UserRoles ur ON ur.UserId=u.Id JOIN dbo.Roles r ON r.Id=ur.RoleId "
               "WHERE r.Name='Admin' ORDER BY u.Id FOR JSON PATH)), 2);")


def main():
    global csrf_cookie, csrf_token
    parser = argparse.ArgumentParser(description="Session checks with real email confirmation. Use a new email address you control.")
    parser.add_argument("--email", required=True, help="An unregistered email address you control; a confirmation email will be sent.")
    args = parser.parse_args()
    bootstrap = expect("CSRF bootstrap", call("/api/auth/csrf", method="GET"), 200)
    csrf_token = bootstrap[1]["requestToken"]
    cookies = SimpleCookie()
    cookies.load(bootstrap[2].get("Set-Cookie", ""))
    csrf_cookie = cookies[CSRF_COOKIE].value
    project = ET.parse(ROOT / "CodyPlus.PL/CodyPlus.PL.csproj")
    secret_id = project.findtext(".//UserSecretsId")
    configuration = json.loads((Path(os.environ["APPDATA"]) / "Microsoft/UserSecrets" / secret_id / "secrets.json").read_text(encoding="utf-8-sig"))
    admin_email = configuration["IdentitySeed:Admin:Email"]
    admin_password = configuration["IdentitySeed:Admin:Password"]
    key = base64.b64decode(configuration["Jwt:Key"])
    before = fingerprint()
    email = args.email
    email_sql = email.replace("'", "''")
    password = secrets.token_urlsafe(24) + "aA1!"
    request = {"fullName": "Session Test Student", "email": email, "password": password,
               "confirmPassword": password, "role": "Admin"}
    student = expect("Register regression", call("/api/auth/register", request), 201)[1]
    assert set(student) == {"id", "fullName", "email", "message", "confirmationEmailSent"}
    assert student["confirmationEmailSent"] is True
    expect("Duplicate registration", call("/api/auth/register", request), 400)
    mismatch = dict(request, email="mismatch-" + email, confirmPassword="Different1!")
    expect("Register password mismatch", call("/api/auth/register", mismatch), 400)
    expect("Register invalid email", call("/api/auth/register", dict(request, email="invalid")), 400)
    expect("Register weak password", call("/api/auth/register", dict(request, email="weak-" + email, password="weak", confirmPassword="weak")), 400)

    expect("Unconfirmed login", call("/api/auth/login", {"email": email, "password": password}), 401)
    input("Open the CodyPlus verification email and click Verify Email, then press Enter to continue. ")

    login = expect("User login", call("/api/auth/login", {"email": email, "password": password}), 200)
    safe_session(login[1])
    assert login[1]["user"]["roles"] == ["User"]
    raw = refresh_cookie(login[2])
    assert login[2].get("Cache-Control") == "no-store"
    token = login[1]["accessToken"]
    header, payload, signature = token.split(".")
    claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
    assert set(claims) == {"sub", "email", "jti", "iat", "role", "nbf", "exp", "iss", "aud"}
    assert claims["sub"] == student["id"] and claims["email"] == email and claims["role"] == "User"
    expected_signature = base64.urlsafe_b64encode(hmac.new(key, f"{header}.{payload}".encode(), hashlib.sha256).digest()).rstrip(b"=").decode()
    assert hmac.compare_digest(signature, expected_signature)
    assert claims["exp"] - claims["iat"] == 15 * 60
    print("PASS safe JSON, HttpOnly/Secure/None cookie, JWT claims/signature/lifetime")

    wrong = expect("Wrong password", call("/api/auth/login", {"email": email, "password": "Wrong1!"}), 401)
    unknown = expect("Unknown email", call("/api/auth/login", {"email": "unknown-" + email, "password": password}), 401)
    assert wrong[1]["code"] == unknown[1]["code"] == "INVALID_CREDENTIALS"
    assert wrong[1]["title"] == unknown[1]["title"] == "Invalid email or password."
    expect("Invalid login model", call("/api/auth/login", {"email": "invalid"}), 400)

    admin = expect("Seeded Admin login", call("/api/auth/login", {"email": admin_email, "password": admin_password}), 200)
    safe_session(admin[1])
    assert "Admin" in admin[1]["user"]["roles"]
    expect("Admin test session logout", call("/api/auth/logout", cookie=refresh_cookie(admin[2])), 204)

    expect("Missing refresh cookie", call("/api/auth/refresh"), 401)
    expect("Invalid refresh cookie", call("/api/auth/refresh", cookie="x" * 86), 401)
    renewed = expect("Refresh rotation", call("/api/auth/refresh", cookie=raw), 200)
    safe_session(renewed[1])
    rotated = refresh_cookie(renewed[2])
    assert rotated != raw and renewed[1]["accessToken"] != token
    expect("Rotated token replay", call("/api/auth/refresh", cookie=raw), 401)

    # Two simultaneous uses of one active token must yield exactly one successful rotation.
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        results = list(pool.map(lambda _: call("/api/auth/refresh", cookie=rotated), range(2)))
    assert sorted(result[0] for result in results) == [200, 401]
    print("PASS concurrent refresh: exactly one 200 and one 401")
    active = refresh_cookie(next(result[2] for result in results if result[0] == 200))
    logout = expect("Logout", call("/api/auth/logout", cookie=active), 204)
    deleted = SimpleCookie()
    deleted.load(logout[2].get("Set-Cookie", ""))
    assert deleted[COOKIE].value == "" and "1970" in deleted[COOKIE]["expires"]
    expect("Refresh after logout", call("/api/auth/refresh", cookie=active), 401)
    expect("Repeated logout", call("/api/auth/logout", cookie=active), 204)
    expect("Logout without cookie", call("/api/auth/logout"), 204)
    expect("Logout invalid cookie", call("/api/auth/logout", cookie="invalid"), 204)

    expiry_login = expect("Login for expiry check", call("/api/auth/login", {"email": email, "password": password}), 200)
    expiring = refresh_cookie(expiry_login[2])
    expiring_hash = hashlib.sha256(expiring.encode()).hexdigest().upper()
    sql(f"UPDATE dbo.RefreshTokens SET ExpiresAt=DATEADD(minute,-1,SYSDATETIMEOFFSET()) WHERE TokenHash='{expiring_hash}' AND UserId='{student['id']}';")
    expect("Expired refresh token", call("/api/auth/refresh", cookie=expiring), 401)
    expect("Logout expired token", call("/api/auth/logout", cookie=expiring), 204)

    raw_hash = hashlib.sha256(raw.encode()).hexdigest().upper()
    assert sql(f"SELECT COUNT(*) FROM dbo.RefreshTokens WHERE TokenHash='{raw_hash}' AND UserId='{student['id']}' AND RevokedAt IS NOT NULL AND ReplacedByTokenHash IS NOT NULL;") == "1"
    assert sql("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE LEN(TokenHash)<>64 OR TokenHash COLLATE Latin1_General_BIN2 LIKE '%[^0-9A-F]%';") == "0"
    assert sql(f"SELECT COUNT(*) FROM dbo.Users WHERE Email='{email_sql}' AND UserName=Email AND FullName='Session Test Student' AND EmailConfirmed=1;") == "1"
    assert sql(f"SELECT r.Name FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id=ur.RoleId WHERE ur.UserId='{student['id']}';") == "User"
    assert sql(f"SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId='{student['id']}' AND RevokedAt IS NULL AND ExpiresAt>SYSDATETIMEOFFSET();") == "0"
    assert fingerprint() == before
    print("PASS database: hash-only tokens, correct user/role, no active test sessions, Admin unchanged")

    document = expect("OpenAPI", call("/openapi/v1.json", method="GET"), 200)[1]
    scheme = document["components"]["securitySchemes"]["Bearer"]
    assert scheme["type"] == "http" and scheme["scheme"] == "bearer"
    for name in ["register", "login", "refresh", "logout", "forgot-password",
                 "resend-password-reset-code", "verify-password-reset-code", "reset-password"]:
        assert not document["paths"]["/api/auth/" + name]["post"].get("security")
    expect("Swagger UI", call("/swagger/index.html", method="GET"), 200)
    print("PASS OpenAPI Bearer scheme and public authentication endpoints")
    print("Test student retained: " + email)
    print("ALL SESSION CHECKS PASSED")


if __name__ == "__main__":
    main()
