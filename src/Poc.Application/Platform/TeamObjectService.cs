using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Common;
using Poc.Application.Persistence;
using Poc.Application.Projection;
using Poc.Domain.Platform;

namespace Poc.Application.Platform;

/// <summary>
/// Places another team's objects in the shared hierarchy and takes them out. It writes no tuple: it records an outbox
/// message and the projector writes, as for this application's own structure (PRD: Tuple lifecycle). There is no relation
/// to name, so a service cannot express a grant.
/// </summary>
public sealed class TeamObjectService(
    IRelationshipReader tuples,
    AccessModelSource accessModel,
    ObjectHierarchy hierarchy,
    ChildObjects children,
    IObjectOutbox outbox,
    IAuthorizationProjector projector)
{
    public static class Codes
    {
        public const string InvalidParent = "invalid_parent";
        public const string UnknownParent = "unknown_parent";
        public const string ParentMismatch = "parent_mismatch";
        public const string HasChildren = "has_children";
    }

    /// <returns><c>true</c> while the engine has not taken the change.</returns>
    public async Task<bool> RegisterAsync(TeamScope team, ResourceRef resource, ResourceRef parent, CancellationToken ct)
    {
        RequireOwnResource(team, resource);
        team.RequireReadable(parent.Type);
        if (!EngineObjectId.IsValid(parent.Id))
            throw new RuleViolationException(TeamAccessService.Codes.InvalidId, $"'{parent.Id}' is not a valid id.");
        if (!accessModel.Current.TypesAllowingParent(parent.Type).Contains(resource.Type))
            throw new RuleViolationException(Codes.InvalidParent, $"The schema does not let a {resource.Type} sit under a {parent.Type}.");
        if (await hierarchy.PlaceAsync(parent, ct).ConfigureAwait(false) is null)
            throw new RuleViolationException(Codes.UnknownParent, $"{parent} does not exist.");
        if (await ParentOfAsync(resource, ct).ConfigureAwait(false) is { } current && current != parent) throw Mismatch(resource);

        var sequence = await outbox.EnqueueAsync(new ObjectRegistered(resource.Type, resource.Id, parent.Type, parent.Id), ct).ConfigureAwait(false);
        await projector.FlushAsync(ct).ConfigureAwait(false);

        // From here the request is accepted, so an engine that cannot be read means "pending", not "refused".
        try
        {
            var waiting = await outbox.IsPendingAsync(sequence, ct).ConfigureAwait(false);
            var now = await ParentOfAsync(resource, ct).ConfigureAwait(false);
            if (now == parent) return false;
            if (now is not null) throw Mismatch(resource);
            if (waiting) return true;
            throw new ConflictException($"{parent} was removed before {resource} could be placed under it.") { Code = Codes.UnknownParent };
        }
        catch (AuthorizationUnavailableException)
        {
            return true;
        }
    }

    /// <returns><c>true</c> while the engine has not taken the change.</returns>
    public async Task<bool> RemoveAsync(TeamScope team, ResourceRef resource, CancellationToken ct)
    {
        RequireOwnResource(team, resource);
        if (await children.AnyAsync(resource, _ => true, ct).ConfigureAwait(false))
            throw new ConflictException($"{resource} still has children and cannot be removed.") { Code = Codes.HasChildren };

        var sequence = await outbox.EnqueueAsync(new ObjectRemoved(resource.Type, resource.Id), ct).ConfigureAwait(false);
        await projector.FlushAsync(ct).ConfigureAwait(false);
        return await outbox.IsPendingAsync(sequence, ct).ConfigureAwait(false);
    }

    private void RequireOwnResource(TeamScope team, ResourceRef resource)
    {
        ArgumentNullException.ThrowIfNull(team);
        team.RequireOwn(resource.Type);
        if (!EngineObjectId.IsValid(resource.Id))
            throw new RuleViolationException(TeamAccessService.Codes.InvalidId, $"'{resource.Id}' is not a valid id.");
        var model = accessModel.Current;
        if (!model.IsLoaded)
            throw new AuthorizationUnavailableException("AccessModel", "The access model has not been read from the engine yet.", isTransient: true);
        if (!model.IsResourceType(resource.Type))
            throw new RuleViolationException(TeamAccessService.Codes.UnknownType, $"The schema has no resource type '{resource.Type}'.");
    }

    private async Task<ResourceRef?> ParentOfAsync(ResourceRef resource, CancellationToken ct)
    {
        var found = await tuples.ReadAsync(new RelationshipFilter(resource.Type, resource.Id, AccessModel.ParentRelation), ct).ConfigureAwait(false);
        return found.Count == 0 ? null : new ResourceRef(found[0].Subject.Type, found[0].Subject.Id);
    }

    private static ConflictException Mismatch(ResourceRef resource) =>
        new($"{resource} already sits under another parent.") { Code = Codes.ParentMismatch };
}
