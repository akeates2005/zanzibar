using Poc.Infrastructure.Startup;

namespace Poc.Api.Hosting;

/// <summary>
/// While the system is not ready (start-up or a System reset is rebuilding both stores or, in preserve mode, a store is
/// missing its data), every <c>/api</c> and <c>/platform</c> request is refused with 503 and the reason, instead of reading stores that cannot
/// give a right answer. <c>/health</c> and the API description stay reachable.
/// </summary>
public sealed class ReadinessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, RuntimeState state, IProblemDetailsService problems)
    {
        ArgumentNullException.ThrowIfNull(context);
        var path = context.Request.Path;
        if (state.NotReadyReason is { } reason
            && (path.StartsWithSegments("/api", StringComparison.Ordinal) || path.StartsWithSegments("/platform", StringComparison.Ordinal)))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "2";
            await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = new Microsoft.AspNetCore.Mvc.ProblemDetails
                {
                    Status = StatusCodes.Status503ServiceUnavailable,
                    Title = "Not ready",
                    Detail = reason,
                },
            }).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }
}
