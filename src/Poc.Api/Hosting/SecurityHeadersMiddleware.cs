namespace Poc.Api.Hosting;

/// <summary>
/// Headers for every response: no guessing of content types, no address sent to other sites, and a policy that lets a response load
/// nothing and be framed by nobody. <see cref="ClientPage"/> sets a policy of its own. They are added as the response starts, because
/// the exception handler clears headers that were set earlier.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.OnStarting(static state =>
        {
            var headers = ((HttpContext)state).Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            if (headers.ContentSecurityPolicy.Count == 0) headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            return Task.CompletedTask;
        }, context);
        return next(context);
    }
}
