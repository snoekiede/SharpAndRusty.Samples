using Microsoft.AspNetCore.Mvc;

namespace LibraryReference.Api.Validation;

public static class ControllerValidationConfiguration
{
    public static IMvcBuilder AddLibraryControllers(this IServiceCollection services) =>
        services.AddControllers(options =>
            {
                options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            })
            .ConfigureApiBehaviorOptions(options =>
            {
                options.InvalidModelStateResponseFactory = context =>
                {
                    var problem = new ValidationProblemDetails(context.ModelState)
                    {
                        Status = StatusCodes.Status400BadRequest,
                        Title = "One or more validation errors occurred."
                    };
                    return new JsonResult(problem)
                    {
                        StatusCode = StatusCodes.Status400BadRequest,
                        ContentType = "application/problem+json"
                    };
                };
            });
}
