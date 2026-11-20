using System.Net;
using System.Text.Json;
using CodyPlus.BLL.Services.Admin;
using CodyPlus.DAL.DTOs.Admin;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;

internal static class AdminOpenApiChecks
{
    public static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>());
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminStudentsController).Assembly);
        builder.Services.AddSwaggerDocumentation();
        await using var app = builder.Build();
        app.MapControllers();
        app.MapOpenApi();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            using var response = await http.GetAsync("/openapi/v1.json");
            Check(response.StatusCode == HttpStatusCode.OK, "local OpenAPI generation succeeds without database/provider services");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;
            JsonElement Resolve(JsonElement schema)
            {
                while (schema.TryGetProperty("$ref", out var reference))
                {
                    schema = root;
                    foreach (var segment in reference.GetString()![2..].Split('/'))
                        schema = schema.GetProperty(segment.Replace("~1", "/").Replace("~0", "~"));
                }
                return schema;
            }
            JsonElement Operation(string path, string method, string[] codes)
            {
                var operation = root.GetProperty("paths").GetProperty(path).GetProperty(method);
                var responses = operation.GetProperty("responses");
                Check(responses.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(codes.Order()),
                    method + " " + path + " documents exact response codes");
                Check(operation.GetProperty("security").EnumerateArray().Any(security => security.TryGetProperty("Bearer", out _)),
                    method + " " + path + " retains Bearer security metadata");
                foreach (var code in new[] { "401", "403", "204", "429", "413" }.Where(codes.Contains))
                    Check(!responses.GetProperty(code).TryGetProperty("content", out var content) || !content.EnumerateObject().Any(),
                        method + " " + path + " " + code + " does not promise a body");
                return responses;
            }
            void Properties(JsonElement responses, string code, string mediaType, params (string Name, string Type)[] expected)
            {
                var schema = Resolve(responses.GetProperty(code).GetProperty("content").GetProperty(mediaType).GetProperty("schema"));
                var properties = schema.GetProperty("properties");
                Check(properties.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(expected.Select(p => p.Name).Order()),
                    code + " " + mediaType + " has the exact JSON fields");
                foreach (var property in expected)
                    Check(Resolve(properties.GetProperty(property.Name)).GetProperty("type").GetString() == property.Type,
                        code + " " + property.Name + " has type " + property.Type);
            }
            var create = Operation("/api/admin/students", "post", ["201", "400", "401", "403", "409", "413", "415", "500"]);
            Properties(create, "201", "application/json", ("studentId", "string"), ("status", "string"));
            Properties(create, "400", "application/json", ("status", "string"));
            Properties(create, "409", "application/json", ("status", "string"));
            var validation = Resolve(create.GetProperty("400").GetProperty("content")
                .GetProperty("application/problem+json").GetProperty("schema"));
            Check(validation.GetProperty("properties").TryGetProperty("errors", out _),
                "Create 400 also documents MVC ValidationProblemDetails");
            var update = Operation("/api/admin/students/{id}", "put", ["200", "400", "401", "403", "404", "409", "415", "500"]);
            Properties(update, "200", "application/json", ("status", "string"), ("emailPending", "boolean"));
            Properties(update, "409", "application/json", ("status", "string"));
            Check(Resolve(update.GetProperty("400").GetProperty("content").GetProperty("application/problem+json")
                .GetProperty("schema")).GetProperty("properties").TryGetProperty("errors", out _), "Edit 400 documents validation errors");
            Operation("/api/admin/students/{id}", "delete", ["204", "401", "403", "404", "500"]);
            Operation("/api/admin/students/{id}/reactivate", "post", ["204", "401", "403", "404", "500"]);
            var resend = Operation("/api/admin/students/{id}/resend-activation", "post", ["202", "401", "403", "404", "409", "429", "500"]);
            Properties(resend, "202", "application/json", ("status", "string"));
            Properties(resend, "409", "application/json", ("status", "string"));

            // Exercise existing controller results directly with a deterministic service; no data or email writes.
            var service = new Responses();
            var controller = new AdminStudentsController(service);
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            void Matches(IActionResult result, int code, object dto)
            {
                Check(result is ObjectResult value && value.StatusCode == code
                    && JsonSerializer.Serialize(value.Value, options) == JsonSerializer.Serialize(dto, options),
                    "controller " + code + " payload still matches its documentation DTO");
            }
            foreach (var sent in new[] { true, false })
            {
                service.EmailSent = sent;
                Matches(await controller.Create(new(), default), 201, new AdminCreateStudentResponse
                { StudentId = "fictional-student", Status = sent ? "ActivationEmailSent" : "ActivationEmailUnavailable" });
                Matches(await controller.ResendActivation("fictional-student", default), 202, new AdminStudentStatusResponse
                { Status = sent ? "ActivationEmailSent" : "ActivationEmailUnavailable" });
            }
            foreach (var pending in new[] { true, false })
            {
                service.EmailPending = pending;
                Matches(await controller.Update("fictional-student", new(), default), 200, new AdminUpdateStudentResponse
                { Status = pending ? "EmailVerificationRequired" : "Updated", EmailPending = pending });
            }
            Check(await controller.Deactivate("fictional-student", default) is NoContentResult
                && await controller.Reactivate("fictional-student", default) is NoContentResult,
                "deactivation and reactivation remain bodyless 204 results");
            Console.WriteLine("Admin OpenAPI checks passed without databases or external services.");
        }
        finally { await app.StopAsync(); }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL Admin OpenAPI: " + label);
        Console.WriteLine("PASS Admin OpenAPI: " + label);
    }

    private sealed class Responses : IAdminStudentService
    {
        public bool EmailSent { get; set; }
        public bool EmailPending { get; set; }
        public Task<(bool Created, bool Duplicate, bool ActivationEmailSent, string? StudentId, bool PasswordPolicyFailed)> CreateAsync(AdminCreateStudentRequest request, CancellationToken cancellationToken)
            => Task.FromResult((true, false, EmailSent, (string?)"fictional-student", false));
        public Task<(bool Updated, bool Duplicate, bool EmailPending)> UpdateAsync(string id, AdminUpdateStudentRequest request, CancellationToken cancellationToken)
            => Task.FromResult((true, false, EmailPending));
        public Task<AdminActivationStatus> ResendActivationAsync(string id, CancellationToken cancellationToken)
            => Task.FromResult(EmailSent ? AdminActivationStatus.Sent : AdminActivationStatus.DeliveryFailed);
        public Task<bool> DeactivateAsync(string id, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> ReactivateAsync(string id, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<AdminStudentListResponse> ListAsync(AdminStudentPageRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AdminStudentDetailsResponse?> GetAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> ConfirmEmailChangeAsync(string id, string token, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
