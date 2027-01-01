using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Common;

namespace Poc.Application.Platform;

/// <summary>
/// The questions a team's service may ask about a user it names. The platform trusts the service to name its own user
/// truthfully; what it limits is which types the service can ask about.
/// </summary>
public sealed class TeamAccessService(IAuthorizer authorizer, AccessModelSource accessModel)
{
    public static class Codes
    {
        public const string UnknownType = "unknown_type";
        public const string UnknownPermission = "unknown_permission";
        public const string InvalidId = "invalid_id";
    }

    public async Task<IReadOnlyDictionary<string, bool>> CheckAsync(
        TeamScope team, string userId, ResourceRef resource, IReadOnlyCollection<string> permissions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(permissions);
        team.RequireReadable(resource.Type);
        RequireId(userId);
        RequireId(resource.Id);
        if (permissions.Count == 0) throw new RuleViolationException(Codes.UnknownPermission, "Name at least one permission.");
        foreach (var permission in permissions) RequirePermission(resource.Type, permission);

        return await authorizer.CheckManyAsync(SubjectRef.User(userId), resource, permissions, ct).ConfigureAwait(false);
    }

    /// <summary>Ids of the team's own resources of one type that the user holds the permission on.</summary>
    public async Task<IReadOnlyList<string>> LookupAsync(
        TeamScope team, string userId, string resourceType, string permission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(team);
        team.RequireOwn(resourceType);
        RequireId(userId);
        RequirePermission(resourceType, permission);

        return await authorizer.LookupResourcesAsync(SubjectRef.User(userId), resourceType, permission, ct).ConfigureAwait(false);
    }

    private static void RequireId(string id)
    {
        if (!EngineObjectId.IsValid(id)) throw new RuleViolationException(Codes.InvalidId, $"'{id}' is not a valid id.");
    }

    /// <summary>Refused here because the engine would answer an unknown name with an error, which reads as an outage.</summary>
    private void RequirePermission(string type, string permission)
    {
        var model = accessModel.Current;
        if (!model.HasType(type)) throw new RuleViolationException(Codes.UnknownType, $"The schema has no type '{type}'.");
        if (!model.HasPermission(type, permission))
            throw new RuleViolationException(Codes.UnknownPermission, $"{type} has no permission '{permission}'.");
    }
}
