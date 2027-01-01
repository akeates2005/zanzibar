using Poc.Application.Common;
using Poc.Application.Platform;
using Poc.Infrastructure;

namespace Poc.Api.Security;

/// <summary>
/// The second way in: a team's service calling as itself. It is told apart from a user by audience, so neither kind of
/// token is accepted by the other's routes without any code having to refuse it.
/// </summary>
public static class ServiceAuthentication
{
    public const string Scheme = "Service";
    public const string ClientIdClaim = "client_id";
    public const string DefaultAudience = "poc-platform";

    /// <summary>The team a client id belongs to, or <c>null</c> when it is not registered.</summary>
    public static TeamScope? TeamOf(PocOptions options, string? clientId)
    {
        ArgumentNullException.ThrowIfNull(options);
        var match = options.Teams.Where(t => t.Value.ClientId == clientId).Select(t => t.Key).ToList();
        return match.Count == 1 ? new TeamScope(match[0]) : null;
    }

    /// <summary>The calling team. The scheme has already refused anyone who is not one, so failing here is a defect.</summary>
    public static TeamScope CallingTeam(this HttpContext http, PocOptions options)
    {
        ArgumentNullException.ThrowIfNull(http);
        return TeamOf(options, http.User.FindFirst(ClientIdClaim)?.Value) ?? throw new UnauthorizedAccessException("Not a registered service.");
    }
}
