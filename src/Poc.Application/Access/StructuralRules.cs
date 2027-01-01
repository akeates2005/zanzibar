using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Application.Common;

namespace Poc.Application.Access;

/// <summary>
/// The same-customer rules for structural tuples on an engine shared by several teams (DECISIONS.md, "Moves and
/// platform-level references"). SpiceDB accepts a reference that crosses customers, and the reference then gives one
/// customer's people access to another's objects, so the writer has to refuse it.
/// <list type="bullet">
/// <item>An object's root customer never changes: not by a move, and not by deleting it and reusing its id.</item>
/// <item>A reference to another team's object needs both objects under the same customer. Platform-level objects have no
/// customer, so they take no part in such references.</item>
/// <item>An object that does not exist, or whose parent chain does not reach <c>platform:main</c>, is refused.</item>
/// </list>
/// The platform service that will call this is not built (NEXT-STEPS step 7), so nothing enforces these rules yet. That
/// service must also refuse role grants and unknown types, and replace the old parent tuple in the same write as the new one.
/// The check and the write are separate requests: see the limits in DECISIONS.md.
/// </summary>
public sealed class StructuralRules(IRelationshipReader tuples, ObjectHierarchy hierarchy, AccessModelSource accessModel)
{
    public static class Codes
    {
        public const string UnknownObject = "unknown_object";
        public const string BrokenParentChain = "broken_parent_chain";
        public const string CrossCustomerMove = "cross_customer_move";
        public const string CrossCustomerReference = "cross_customer_reference";
        public const string PlatformLevelReference = "platform_level_reference";
        public const string IdAlreadyUsed = "id_already_used";
        public const string ParentCycle = "parent_cycle";
    }

    /// <summary>
    /// Returns if the tuple may be written, and throws <see cref="RuleViolationException"/> if not. One entry point for both
    /// kinds of structural tuple, so that a caller cannot pass a <c>parent</c> tuple to the wrong rule.
    /// </summary>
    public Task RequireWritableAsync(Relationship tuple, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        var target = new ResourceRef(tuple.Subject.Type, tuple.Subject.Id);
        return tuple.Relation == AccessModel.ParentRelation
            ? RequireParentAsync(tuple.Resource, target, ct)
            : RequireReferenceAsync(tuple.Resource, target, ct);
    }

    private async Task RequireReferenceAsync(ResourceRef from, ResourceRef to, CancellationToken ct)
    {
        // Inside one team's types, what may point where is that team's own business.
        if (Namespace(from.Type) == Namespace(to.Type)) return;

        var source = await PlaceAsync(from, ct).ConfigureAwait(false);
        var target = await PlaceAsync(to, ct).ConfigureAwait(false);
        if (source.RootCustomerId is null || target.RootCustomerId is null)
            throw new RuleViolationException(Codes.PlatformLevelReference,
                $"{from} cannot reference {to}: a reference between teams needs both objects to belong to a customer.");
        if (source.RootCustomerId != target.RootCustomerId)
            throw new RuleViolationException(Codes.CrossCustomerReference,
                $"{from} cannot reference {to}: they belong to different customers.");
    }

    private async Task RequireParentAsync(ResourceRef resource, ResourceRef parent, CancellationToken ct)
    {
        var current = await tuples.ReadAsync(
            new RelationshipFilter(resource.Type, resource.Id, AccessModel.ParentRelation), ct).ConfigureAwait(false);
        var target = await PlaceAsync(parent, ct).ConfigureAwait(false);

        if (current.Count == 0)
        {
            await RequireUnusedAsync(resource, ct).ConfigureAwait(false);
            return;
        }

        var source = await PlaceAsync(resource, ct).ConfigureAwait(false);
        if (source.Ancestors[^1] == parent) return; // a replay of the tuple that is already there

        if (parent == resource || target.Ancestors.Contains(resource))
            throw new RuleViolationException(Codes.ParentCycle, $"{resource} cannot move under {parent}, which is inside it.");
        if (source.RootCustomerId != target.RootCustomerId)
            throw new RuleViolationException(Codes.CrossCustomerMove, $"{resource} cannot move to another customer.");
    }

    /// <summary>
    /// A new object must be new to the engine on both sides of a tuple. A surviving reference to the id, or a role or
    /// reference left on it, would otherwise reach across to whichever customer the id is used for next.
    /// </summary>
    private async Task RequireUnusedAsync(ResourceRef resource, CancellationToken ct)
    {
        var asSubject = new SubjectFilter(resource.Type, resource.Id);
        var used = await tuples.AnyAsync(new RelationshipFilter(resource.Type, resource.Id), ct).ConfigureAwait(false);
        foreach (var type in accessModel.Current.TypesWithRelations)
        {
            if (used) break;
            used = await tuples.AnyAsync(new RelationshipFilter(type, Subject: asSubject), ct).ConfigureAwait(false);
        }

        if (used)
            throw new RuleViolationException(Codes.IdAlreadyUsed,
                $"{resource} cannot be created: the engine still holds tuples that name it.");
    }

    /// <summary>
    /// The object's placement, once its chain is known to reach the platform. <see cref="ObjectPlacement.RootCustomerId"/>
    /// alone cannot tell: it is <c>null</c> for a broken chain too, and names a customer that may not exist.
    /// </summary>
    private async Task<ObjectPlacement> PlaceAsync(ResourceRef resource, CancellationToken ct)
    {
        var placement = await hierarchy.PlaceAsync(resource, ct).ConfigureAwait(false)
            ?? throw new RuleViolationException(Codes.UnknownObject, $"{resource} does not exist.");
        var top = placement.Ancestors.Count == 0 ? resource : placement.Ancestors[0];
        return top == PlatformSchema.Main
            ? placement
            : throw new RuleViolationException(Codes.BrokenParentChain, $"The parents of {resource} do not lead to the platform.");
    }

    /// <summary>The owning team: the prefix of the type. The platform's own types have none.</summary>
    private static string Namespace(string type) => type.Contains('/') ? type[..type.IndexOf('/')] : string.Empty;
}
