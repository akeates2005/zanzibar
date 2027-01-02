using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Application.Common;

namespace Poc.Application.Registry;

/// <summary>
/// The structural tuples a team's program may write through the platform service: an object's parent, and its references to other
/// objects. Who holds which role is Access Management's business, never a team's.
/// <para>
/// Every write carries as preconditions what it was allowed on: the program's place in the registry, and the parents and the
/// absences that <see cref="StructuralRules"/> looked at. If any has changed in between, the engine refuses the write.
/// </para>
/// </summary>
public sealed class TeamWrites(ClientScope scope, StructuralRules rules, AccessModelSource accessModel, IConditionalRelationshipStore tuples)
{
    /// <summary>The engine's default limit for one write.</summary>
    private const int UpdatesPerWrite = 1000;

    public static class Codes
    {
        public const string PlatformType = "platform_type";
        public const string UnknownType = "unknown_type";
        public const string UnknownRelation = "unknown_relation";
        public const string RoleGrant = "role_grant";
        public const string SubjectNotAccepted = "subject_not_accepted";
        public const string ParentRequired = "parent_required";
        public const string HasChildren = "has_children";
    }

    /// <summary>Creates an object (its parent tuple), moves it (a new parent replaces the old one), or adds a reference.</summary>
    /// <returns>The write's ZedToken.</returns>
    public async Task<string> WriteAsync(string client, Relationship tuple, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        var model = await RequireStructuralAsync(tuple, ct).ConfigureAwait(false);
        var owned = await scope.RequireWriteAsync(client, tuple.Resource.Type, ct).ConfigureAwait(false);
        if (!model.Accepts(tuple.Resource.Type, tuple.Relation, tuple.Subject))
            throw new RuleViolationException(Codes.SubjectNotAccepted, $"'{tuple.Relation}' of {tuple.Resource.Type} does not accept {tuple.Subject}.");

        var plan = await rules.PlanAsync(tuple, ct).ConfigureAwait(false);
        return await tuples.WriteAsync(plan.Updates, [.. owned, .. plan.Preconditions], ct).ConfigureAwait(false);
    }

    /// <summary>Removes a reference. Removing one that is not there is allowed, so a replay is harmless.</summary>
    /// <returns>The write's ZedToken.</returns>
    public async Task<string> DeleteAsync(string client, Relationship tuple, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        var model = await RequireStructuralAsync(tuple, ct).ConfigureAwait(false);
        var owned = await scope.RequireWriteAsync(client, tuple.Resource.Type, ct).ConfigureAwait(false);
        if (tuple.Relation == AccessModel.ParentRelation)
            throw new RuleViolationException(Codes.ParentRequired, $"{tuple.Resource} cannot be without a parent. Move it or delete it.");
        if (!model.Accepts(tuple.Resource.Type, tuple.Relation, tuple.Subject))
            throw new RuleViolationException(Codes.SubjectNotAccepted, $"'{tuple.Relation}' of {tuple.Resource.Type} does not accept {tuple.Subject}.");
        return await tuples.WriteAsync([RelationshipUpdate.Delete(tuple)], owned, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes an object: its parent, its references and every role on it. Refused while another object has it as its parent.
    /// References from elsewhere stay, and give nobody anything; until they are gone the id cannot be used again.
    /// </summary>
    /// <returns>The write's ZedToken, or <c>null</c> when the engine holds nothing of the object.</returns>
    public async Task<string?> DeleteObjectAsync(string client, ResourceRef resource, CancellationToken ct)
    {
        var model = await RequireTypeAsync(resource, ct).ConfigureAwait(false);
        var owned = await scope.RequireWriteAsync(client, resource.Type, ct).ConfigureAwait(false);

        var children = model.TypesWithParent(resource.Type)
            .Select(type => new RelationshipFilter(type, Relation: AccessModel.ParentRelation, Subject: new SubjectFilter(resource.Type, resource.Id))).ToList();
        foreach (var filter in children)
        {
            if (await tuples.AnyAsync(filter, ct).ConfigureAwait(false))
                throw new RuleViolationException(Codes.HasChildren, $"{resource} still has objects of type {filter.ResourceType} under it.");
        }

        // The parent goes last, so that an object too large for one write exists until everything else is gone.
        var held = (await tuples.ReadAsync(new RelationshipFilter(resource.Type, resource.Id), ct).ConfigureAwait(false))
            .OrderBy(t => t.Relation == AccessModel.ParentRelation).Select(RelationshipUpdate.Delete).ToList();
        RelationshipPrecondition[] preconditions = [.. owned, .. children.Select(RelationshipPrecondition.None)];
        string? token = null;
        foreach (var part in held.Chunk(UpdatesPerWrite)) token = await tuples.WriteAsync(part, preconditions, ct).ConfigureAwait(false);
        return token;
    }

    private async Task<AccessModel> RequireStructuralAsync(Relationship tuple, CancellationToken ct)
    {
        var model = await RequireTypeAsync(tuple.Resource, ct).ConfigureAwait(false);
        var type = tuple.Resource.Type;
        if (!model.HasRelation(type, tuple.Relation))
            throw new RuleViolationException(Codes.UnknownRelation, $"{type} has no relation '{tuple.Relation}'.");
        // The second half stands even if the schema lets a relation take people and objects alike, which its checks refuse.
        if (model.IsGrantable(type, tuple.Relation) || tuple.Subject.Type is UserSchema.Type or GroupSchema.Type)
            throw new RuleViolationException(Codes.RoleGrant, $"'{tuple.Relation}' on {type} says who has access. Grant it through Access Management.");
        if (!EngineObjectId.IsValid(tuple.Subject.Id))
            throw new RuleViolationException(TeamReads.Codes.InvalidObject, $"'{tuple.Subject.Id}' cannot be an object's id.");
        return model;
    }

    /// <summary>Reads the schema afresh: what is a role and what is not must be today's answer.</summary>
    private async Task<AccessModel> RequireTypeAsync(ResourceRef resource, CancellationToken ct)
    {
        if (SchemaNames.PrefixOf(resource.Type) == SchemaNames.PlatformPrefix)
            throw new RuleViolationException(Codes.PlatformType, $"{resource.Type} belongs to the platform.");
        var model = await accessModel.LoadAsync(ct).ConfigureAwait(false);
        if (!model.IsResourceType(resource.Type)) throw new RuleViolationException(Codes.UnknownType, $"There is no resource type '{resource.Type}'.");
        if (!EngineObjectId.IsValid(resource.Id))
            throw new RuleViolationException(TeamReads.Codes.InvalidObject, $"'{resource.Id}' cannot be an object's id.");
        return model;
    }
}
