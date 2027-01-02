using Poc.Application.Authorization;
using Poc.Application.Common;
using Poc.Application.Queries;
using Poc.Domain.Directory;

namespace Poc.Application.Access;

/// <summary>A relation granted (or revoked) on a resource to a subject.</summary>
public sealed record GrantTarget(ResourceRef Resource, string Relation, SubjectRef Subject)
{
    public Relationship ToRelationship() => new(Resource, Relation, Subject);
}

public sealed record GrantResult(long AuditId, string ZedToken);

public sealed record GroupCommandResult(string GroupId, bool AuthorisationPending);

/// <summary>
/// What the rest of the application may ask Access Management to change. The implementation is internal to
/// <c>Poc.AccessManagement</c>, so this is the whole way in: the endpoints, the default grant, seeding and bootstrap all call it.
/// </summary>
public interface IAccessCommands
{
    Task<GrantResult> GrantAsync(Actor actor, GrantTarget grant, CancellationToken ct);

    Task<GrantResult> RevokeAsync(Actor actor, GrantTarget grant, CancellationToken ct);

    Task<GrantResult> AddGroupMemberAsync(Actor actor, string groupId, SubjectRef member, CancellationToken ct);

    Task<GrantResult> RemoveGroupMemberAsync(Actor actor, string groupId, SubjectRef member, CancellationToken ct);

    /// <summary>
    /// Creates a group and flushes its owner tuple. The caller must already have checked <c>create_group</c> on the
    /// owner (the endpoint filter does, as for every create route).
    /// </summary>
    Task<GroupCommandResult> CreateGroupAsync(
        Actor actor, GroupOwnerType ownerType, string ownerId, string name, CancellationToken ct, string? id = null);

    /// <summary>
    /// Deletes a group, every grant to it and every membership it appears in. The caller must already have checked
    /// <c>manage</c> on it.
    /// </summary>
    /// <returns>Whether the engine still has to be told.</returns>
    Task<bool> DeleteGroupAsync(Actor actor, string groupId, CancellationToken ct);
}

/// <summary>What the rest of the application may ask Access Management about grants, groups and their audit.</summary>
public interface IAccessQueries
{
    /// <summary>Direct grants on the object, plus each ancestor's administrators and the platform's support subjects.</summary>
    Task<GrantsView> GrantsAsync(ResourceRef resource, CancellationToken ct);

    /// <summary>Every user who holds the permission, however they got it: directly, through groups, or by inheritance.</summary>
    Task<IReadOnlyList<SubjectView>> EffectiveAsync(ResourceRef resource, string permission, CancellationToken ct);

    /// <summary>The groups this caller may grant on <paramref name="resource"/> under the service rules.</summary>
    Task<IReadOnlyList<GroupSummary>> GrantableGroupsAsync(Actor actor, ResourceRef resource, CancellationToken ct);

    /// <summary>Allowed or denied for any user, permission and resource, with the engine's trace where it returns one.</summary>
    Task<CheckExplanation> ExplainAsync(string userId, string permission, ResourceRef resource, CancellationToken ct);

    Task<IReadOnlyList<GrantAuditView>> AuditAsync(ResourceRef resource, CancellationToken ct);

    /// <summary>A group with its members and every place it has been granted or nested.</summary>
    Task<GroupDetailView> GroupDetailAsync(string groupId, CancellationToken ct);

    /// <summary>The caller's answer for every permission of the object's type, and its ancestors.</summary>
    Task<AccessObjectView> AccessObjectAsync(Actor actor, ResourceRef resource, CancellationToken ct);
}

/// <summary>The stable codes a refused grant or group change carries. Clients act on them, so they are part of the contract.</summary>
public static class GrantRuleCodes
{
    public const string UnknownRelation = "unknown_relation";
    public const string InvalidSubject = "invalid_subject";
    public const string GroupOwnerMismatch = "group_owner_mismatch";
    public const string GroupSelfNesting = "group_self_nesting";
    public const string GroupCycle = "group_cycle";
    public const string UnknownSubject = "unknown_subject";
}
