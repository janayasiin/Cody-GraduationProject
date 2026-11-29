using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using CodyPlus.PL.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace CodyPlus.PL.Extensions;

public static class SwaggerExtensions
{
    public static IServiceCollection AddSwaggerDocumentation(this IServiceCollection services)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, context, cancellationToken) =>
            {
                document.Components ??= new();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "Enter the access token only. Swagger adds the Bearer prefix."
                };
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, cancellationToken) =>
            {
                var metadata = context.Description.ActionDescriptor.EndpointMetadata;
                if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
                {
                    operation.Security = [new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
                    }];
                }
                return Task.CompletedTask;
            });
            options.AddOperationTransformer(async (operation, context, cancellationToken) =>
            {
                // These writes have both business status objects and MVC validation details at 400.
                if (context.Description.ActionDescriptor is ControllerActionDescriptor action
                    && ((action.ControllerTypeInfo.AsType() == typeof(AdminStudentsController)
                            && action.MethodInfo.Name == nameof(AdminStudentsController.Create))
                        || (action.ControllerTypeInfo.AsType() == typeof(LessonsController)
                            && action.MethodInfo.Name == nameof(LessonsController.Save)))
                    && operation.Responses?.TryGetValue("400", out var response) == true
                    && response is OpenApiResponse documentedResponse)
                {
                    documentedResponse.Content ??= new Dictionary<string, OpenApiMediaType>();
                    documentedResponse.Content["application/problem+json"] = new OpenApiMediaType
                    {
                        Schema = await context.GetOrCreateSchemaAsync(typeof(ValidationProblemDetails),
                            cancellationToken: cancellationToken)
                    };
                }
            });
        });
        return services;
    }
}
