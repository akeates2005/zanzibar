using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Persistence;

namespace Poc.Application.Platform;

/// <summary>
/// Whether anything names an object as its parent, so that no object is ever outlived by a child (PRD: Aggregates and
/// events). Read from the engine, which holds every team's structure, and from registrations still waiting to reach it.
/// </summary>
public sealed class ChildObjects(IRelationshipReader tuples, AccessModelSource accessModel, IObjectOutbox outbox)
{
    /// <param name="parent">The object about to go.</param>
    /// <param name="includeType">Which types of child to look for.</param>
    /// <param name="ct">Cancels the search.</param>
    public async Task<bool> AnyAsync(ResourceRef parent, Func<string, bool> includeType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(includeType);
        var model = accessModel.Current;
        if (!model.IsLoaded)
            throw new AuthorizationUnavailableException("AccessModel", "The access model has not been read from the engine yet.", isTransient: true);

        var types = model.TypesAllowingParent(parent.Type).Where(includeType).ToList();
        if (types.Count == 0) return false;

        // The outbox first: a message applied between the two reads is then found in the engine.
        var waiting = await outbox.PendingRegistrationsAsync(ct).ConfigureAwait(false);
        if (waiting.Any(r => r.ParentType == parent.Type && r.ParentId == parent.Id && includeType(r.ObjectType))) return true;

        foreach (var type in types)
        {
            var filter = new RelationshipFilter(type, Relation: AccessModel.ParentRelation, Subject: new SubjectFilter(parent.Type, parent.Id));
            if (await tuples.AnyAsync(filter, ct).ConfigureAwait(false)) return true;
        }

        return false;
    }
}
