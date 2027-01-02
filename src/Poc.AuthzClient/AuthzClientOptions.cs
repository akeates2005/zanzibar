namespace Poc.AuthzClient;

/// <summary>Where the platform service and the issuer are, and who this program is. All of it comes from configuration.</summary>
public sealed class AuthzClientOptions
{
    /// <summary>The platform service, e.g. <c>http://localhost:5070</c>.</summary>
    public Uri? ServiceUrl { get; set; }

    /// <summary>The issuer's token endpoint, e.g. <c>http://localhost:5090/connect/token</c>.</summary>
    public Uri? TokenUrl { get; set; }

    /// <summary>This program's id at the issuer, as listed under <c>clients</c> in the team's <c>team.yaml</c>.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>A secret. Never log it or keep it in source.</summary>
    public string ClientSecret { get; set; } = "";

    /// <summary>Sent when signing in, for an issuer that picks the audience from it. The stub issuer needs none.</summary>
    public string? Scope { get; set; }

    /// <summary>How long one question or write may take, signing in included.</summary>
    public TimeSpan Deadline { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Permits plain HTTP, which shows the secret and the token to the network: local development only.</summary>
    public bool AllowInsecureTransport { get; set; }

    internal void Validate()
    {
        RequireUrl(ServiceUrl, nameof(ServiceUrl));
        RequireUrl(TokenUrl, nameof(TokenUrl));
        if (string.IsNullOrWhiteSpace(ClientId)) throw new InvalidOperationException($"{nameof(ClientId)} is not configured.");
        if (string.IsNullOrWhiteSpace(ClientSecret)) throw new InvalidOperationException($"{nameof(ClientSecret)} is not configured.");
        if (Deadline <= TimeSpan.Zero) throw new InvalidOperationException($"{nameof(Deadline)} must be more than zero.");
    }

    private void RequireUrl(Uri? url, string name)
    {
        if (url is not { IsAbsoluteUri: true }) throw new InvalidOperationException($"{name} is not configured.");
        if (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && AllowInsecureTransport))
            throw new InvalidOperationException($"{name} must be an https address. Set {nameof(AllowInsecureTransport)} for local development only.");
    }
}
