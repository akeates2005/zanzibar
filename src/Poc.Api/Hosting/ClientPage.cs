using System.Security.Cryptography;
using Poc.Api.Security;

namespace Poc.Api.Hosting;

/// <summary>
/// The built client's entry page, sent with a Content-Security-Policy that runs only this origin's scripts and styles. The design
/// library adds <c>style</c> elements while the page runs, so the page carries a nonce that is new on every response, and the client
/// puts it on those elements. That is why the page is filled in per request rather than served as a static file.
/// </summary>
public sealed class ClientPage
{
    /// <summary>What the build writes where the nonce belongs (<c>html.cspNonce</c> in <c>web/vite.config.ts</c>).</summary>
    public const string NoncePlaceholder = "__CSP_NONCE__";

    private static readonly string[] Methods = [HttpMethods.Get, HttpMethods.Head];

    private readonly string _html;
    private readonly string _connect;

    /// <param name="html">The built <c>index.html</c>.</param>
    /// <param name="issuer">The token issuer's public address: the one other origin the client calls.</param>
    public ClientPage(string html, string? issuer)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (!html.Contains(NoncePlaceholder, StringComparison.Ordinal))
            throw new InvalidOperationException($"The client's index.html has no {NoncePlaceholder}, so its styles would be blocked. Build it with web/vite.config.ts.");

        _html = html;
        _connect = Uri.TryCreate(issuer, UriKind.Absolute, out var address) ? $"'self' {address.GetLeftPart(UriPartial.Authority)}" : "'self'";
    }

    /// <summary>
    /// Serves the page at its own addresses and at every path that is not a file, so a client-side route survives a reload. It never
    /// answers for <c>/api</c>, <c>/health</c> or the API description.
    /// </summary>
    public void Map(IEndpointRouteBuilder routes)
    {
        foreach (var path in (string[])["/", "/index.html"]) Declare(routes.MapMethods(path, Methods, SendAsync));
        Declare(routes.MapMethods("{*path:nonfile:regex(^(?!api/|api$|health|openapi/).*)}", Methods, SendAsync)).WithOrder(int.MaxValue);
    }

    private static IEndpointConventionBuilder Declare(IEndpointConventionBuilder page) => page.AllowAnonymous().ExcludeFromDescription()
        .WithMetadata(new AccessRequirement.Anonymous("The built client's entry page: no data."));

    private Task SendAsync(HttpContext context)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var response = context.Response;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.CacheControl = "no-store"; // a stored copy would use the same nonce again
        response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'self'; style-src 'self' 'nonce-{nonce}'; img-src 'self' data:; font-src 'self'; "
            + $"connect-src {_connect}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        return response.WriteAsync(_html.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal), context.RequestAborted);
    }
}
