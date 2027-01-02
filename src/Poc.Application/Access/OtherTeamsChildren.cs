using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;

namespace Poc.Application.Access;

/// <summary>
/// Whether another team's objects sit directly under one of this application's, so that none is outlived by a child (PRD:
/// Aggregates and events). Those objects are in no table here; only the engine knows them.
/// </summary>
public sealed class OtherTeamsChildren(IRelationshipReader tuples, AccessModelSource accessModel)
{
    public async Task<bool> AnyAsync(ResourceRef parent, CancellationToken ct)
    {
        var model = accessModel.Current;
        if (!model.IsLoaded)
            throw new AuthorizationUnavailableException("AccessModel", "The access model has not been read from the engine yet.", isTransient: true);

        foreach (var type in model.TypesWithParent(parent.Type).Except(SchemaRequirements.Types))
        {
            var under = new RelationshipFilter(type, Relation: AccessModel.ParentRelation, Subject: new SubjectFilter(parent.Type, parent.Id));
            if (await tuples.AnyAsync(under, ct).ConfigureAwait(false)) return true;
        }

        return false;
    }
}
