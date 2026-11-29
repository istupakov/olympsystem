using Microsoft.AspNetCore.Mvc;

using Olymp.WebApp.Resources;
using Olymp.WebApp.Services;
using Olymp.WebApp.Services.Checker;

namespace Olymp.WebApp.Api;

/// <summary>Source code to run with an active database compiler.</summary>
public sealed record TrialRunRequest(int CompilerId, string Source);

internal static class TrialRunEndpoints
{
    public static void MapTrialRunApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api").RequireAuthorization(PolicyNames.TrialRunApi)
            .WithMetadata(new SkipStatusCodePagesAttribute());
        api.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (EntityNotFoundException) { return Results.NotFound(); }
            catch (OperationValidationException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (TrialRunUnavailableException)
            {
                return Results.Problem(SiteResources.StaffNoMatchingRunner, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });
        api.MapGet("/compilers", async (TrialRunService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetCompilersAsync(token)));
        api.MapPost("/problems/{id:int}/run", async (int id, TrialRunRequest request,
            TrialRunService service, CancellationToken token) =>
            TypedResults.Ok(await service.RunAsync(new(id, request.CompilerId, request.Source), token)));
        api.MapPost("/problems/{id:int}/validate", async (int id, TrialRunRequest request,
            TrialRunService service, CancellationToken token) =>
            TypedResults.Ok(await service.ValidateAsync(new(id, request.CompilerId, request.Source), token)));
    }
}
