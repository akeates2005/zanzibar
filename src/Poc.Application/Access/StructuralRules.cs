using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Application.Common;

namespace Poc.Application.Access;

/// <summary>One write that the rules allow, and what must still be true when it reaches the engine.</summary>
public sealed record StructuralPlan(IReadOnlyList<RelationshipUpdate> Updates, IReadOnlyList<RelationshipPrecondition> Preconditions);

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
/// The platform service asks before every structural write (<see cref="Registry.TeamWrites"/>), which also refuses roles and
/// unknown types. The check and the write are separate requests, so each plan states what it relied on.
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
    /// How to write the tuple, if it may be written; throws <see cref="RuleViolationException"/> if not. One entry point for both
    /// kinds of structural tuple, so that a caller cannot pass a <c>parent</c> tuple to the wrong rule.
    /// </summary>
    public async Task<StructuralPlan> PlanAsync(Relationship tuple, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        var target = new ResourceRef(tuple.Subject.Type, tuple.Subject.Id);
        if (tuple.Relation == AccessModel.ParentRelation) return await PlanParentAsync(tuple, target, ct).ConfigureAwait(false);
        return new StructuralPlan([RelationshipUpdate.Touch(tuple)], await RequireReferenceAsync(tuple.Resource, target, ct).ConfigureAwait(false));
    }

    private async Task<IReadOnlyList<RelationshipPrecondition>> RequireReferenceAsync(ResourceRef from, ResourceRef to, CancellationToken ct)
    {
        // Inside one team's types, what may point where is that team's own business.
        if (Namespace(from.Type) == Namespace(to.Type)) return [];

        var source = await PlaceAsync(from, ct).ConfigureAwait(false);
        var target = await PlaceAsync(to, ct).ConfigureAwait(false);
        if (source.RootCustomerId is null || target.RootCustomerId is null)
            throw new RuleViolationException(Codes.PlatformLevelReference,
                $"{from} cannot reference {to}: a reference between teams needs both objects to belong to a customer.");
        if (source.RootCustomerId != target.RootCustomerId)
            throw new RuleViolationException(Codes.CrossCustomerReference,
                $"{from} cannot reference {to}: they belong to different customers.");
        return [.. Chain(source), .. Chain(target)];
    }

    private async Task<StructuralPlan> PlanParentAsync(Relationship tuple, ResourceRef parent, CancellationToken ct)
    {
        var resource = tuple.Resource;
        var touch = RelationshipUpdate.Touch(tuple);
        var current = await tuples.ReadAsync(
            new RelationshipFilter(resource.Type, resource.Id, AccessModel.ParentRelation), ct).ConfigureAwait(false);
        var target = await PlaceAsync(parent, ct).ConfigureAwait(false);

        if (current.Count == 0) return new StructuralPlan([touch], [.. await RequireUnusedAsync(resource, ct).ConfigureAwait(false), .. Chain(target)]);

        var source = await PlaceAsync(resource, ct).ConfigureAwait(false);
        if (source.Ancestors[^1] == parent) return new StructuralPlan([touch], [.. Chain(source)]); // a replay of the tuple that is already there

        if (parent == resource || target.Ancestors.Contains(resource))
            throw new RuleViolationException(Codes.ParentCycle, $"{resource} cannot move under {parent}, which is inside it.");
        if (source.RootCustomerId != target.RootCustomerId)
            throw new RuleViolationException(Codes.CrossCustomerMove, $"{resource} cannot move to another customer.");
        return new StructuralPlan([RelationshipUpdate.Delete(current[0]), touch], [.. Chain(source), .. Chain(target)]);
    }

    /// <summary>
    /// A new object must be new to the engine on both sides of a tuple. A surviving reference to the id, or a role or
    /// reference left on it, would otherwise reach across to whichever customer the id is used for next.
    /// </summary>
    private async Task<IEnumerable<RelationshipPrecondition>> RequireUnusedAsync(ResourceRef resource, CancellationToken ct)
    {
        var asSubject = new SubjectFilter(resource.Type, resource.Id);
        List<RelationshipFilter> uses =
        [
            new RelationshipFilter(resource.Type, resource.Id),
            .. accessModel.Current.TypesWithRelations.Select(type => new RelationshipFilter(type, Subject: asSubject)),
        ];
        foreach (var use in uses)
        {
            if (await tuples.AnyAsync(use, ct).ConfigureAwait(false))
                throw new RuleViolationException(Codes.IdAlreadyUsed,
                    $"{resource} cannot be created: the engine still holds tuples that name it.");
        }

        return uses.Select(RelationshipPrecondition.None);
    }

    /// <summary>The parent tuples that place the object, from itself up to the platform.</summary>
    private static IEnumerable<RelationshipPrecondition> Chain(ObjectPlacement placement)
    {
        var child = placement.Resource;
        foreach (var parent in placement.Ancestors.Reverse())
        {
            yield return RelationshipPrecondition.Holds(new(child, AccessModel.ParentRelation, new SubjectRef(parent.Type, parent.Id)));
            child = parent;
        }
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
