using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.PL.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace CodyPlus.PL.Extensions;

public static class AuthenticationResponseExtensions
{
    public static IMvcBuilder AddAuthenticationResponseCodes(this IMvcBuilder builder) =>
        builder.ConfigureApiBehaviorOptions(options =>
        {
            var defaultFactory = options.InvalidModelStateResponseFactory;
            options.InvalidModelStateResponseFactory = context =>
            {
                var response = defaultFactory(context);
                if (context.ActionDescriptor is ControllerActionDescriptor action
                    && action.ControllerTypeInfo.AsType() == typeof(AuthController)
                    && response is ObjectResult { Value: ValidationProblemDetails problem })
                {
                    // Preserve framework field errors, status, and content types.
                    // Model binding/validation failures share a generic code, not parsed English text.
                    problem.Extensions["code"] = AuthenticationCodes.ValidationFailed;
                }
                return response;
            };
        });
}
