using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Common;

namespace Poc.Application.Registry;

/// <summary>
/// The questions a team's program may ask the engine through the platform service. Each is refused unless the program's scope
/// covers it. Answers are fully consistent, or at least as fresh as the ZedToken that the caller sends.
/// </summary>
public sealed class TeamReads(
    ClientScope scope, AccessModelSource accessModel, IAuthorizer current, IAuthorizerAtRevision atRevision, IRelationshipReader tuples)
{
    public static class Codes
    {
        public const string UnknownPermission = "unknown_permission";
        public const string InvalidObject = "invalid_object";
        public const string InvalidSubject = "invalid_subject";
    }

    public async Task<IReadOnlyDictionary<string, bool>> CheckAsync(
        string client, SubjectRef subject, ResourceRef resource, IReadOnlyCollection<string> permissions, string? zedToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        foreach (var permission in permissions.Distinct(StringComparer.Ordinal))
            await RequirePermissionAsync(client, resource.Type, permission, ct).ConfigureAwait(false);
        await RequireSubjectAsync(client, subject, ct).ConfigureAwait(false);
        RequireId(resource);
        return await Engine(zedToken).CheckManyAsync(subject, resource, permissions, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> LookupResourcesAsync(
        string client, SubjectRef subject, string resourceType, string permission, string? zedToken, CancellationToken ct)
    {
        await RequirePermissionAsync(client, resourceType, permission, ct).ConfigureAwait(false);
        await RequireSubjectAsync(client, subject, ct).ConfigureAwait(false);
        return await Engine(zedToken).LookupResourcesAsync(subject, resourceType, permission, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SubjectRef>> LookupSubjectsAsync(
        string client, ResourceRef resource, string permission, string subjectType, string? zedToken, CancellationToken ct)
    {
        await RequirePermissionAsync(client, resource.Type, permission, ct).ConfigureAwait(false);
        await scope.RequireSubjectAsync(client, subjectType, ct).ConfigureAwait(false);
        if (!accessModel.Current.HasType(subjectType)) throw new RuleViolationException(Codes.InvalidSubject, $"There is no type '{subjectType}'.");
        RequireId(resource);
        return await Engine(zedToken).LookupSubjectsAsync(resource, permission, subjectType, ct).ConfigureAwait(false);
    }

    /// <summary>The tuples of one of the program's own types.</summary>
    public async Task<IReadOnlyList<Relationship>> ReadAsync(string client, RelationshipFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await scope.RequireTupleReadAsync(client, filter.ResourceType, ct).ConfigureAwait(false);
        var model = await accessModel.LoadAsync(ClientScope.ReadLifetime, ct).ConfigureAwait(false);
        if (!model.HasType(filter.ResourceType)
            || (filter.Relation is { } relation && !model.HasRelation(filter.ResourceType, relation))
            || (filter.ResourceId is { } id && !EngineObjectId.IsValid(id))
            || (filter.Subject is { } subject && !IsKnown(model, subject)))
            throw new RuleViolationException(Codes.InvalidObject, "The filter names a type, relation or id that cannot exist.");
        return await tuples.ReadAsync(filter, ct).ConfigureAwait(false);
    }

    private static bool IsKnown(AccessModel model, SubjectFilter subject) =>
        model.HasType(subject.SubjectType)
        && (subject.SubjectId is not { } id || EngineObjectId.IsValid(id))
        && (subject.SubjectRelation is null or "" || IsRelationOrPermission(model, subject.SubjectType, subject.SubjectRelation));

    private static bool IsRelationOrPermission(AccessModel model, string type, string name) =>
        model.HasRelation(type, name) || model.HasPermission(type, name);

    private IAuthorizer Engine(string? zedToken) => string.IsNullOrEmpty(zedToken) ? current : atRevision.AtLeastAsFreshAs(zedToken);

    /// <summary>Scope first, so that a program learns nothing about a type it may not read, not even whether it exists.</summary>
    private async Task RequirePermissionAsync(string client, string type, string permission, CancellationToken ct)
    {
        await scope.RequireReadAsync(client, type, permission, ct).ConfigureAwait(false);
        var model = await accessModel.LoadAsync(ClientScope.ReadLifetime, ct).ConfigureAwait(false);
        if (!model.HasPermission(type, permission))
            throw new RuleViolationException(Codes.UnknownPermission, $"'{permission}' is not a permission of {type}.");
    }

    private async Task RequireSubjectAsync(string client, SubjectRef subject, CancellationToken ct)
    {
        await scope.RequireSubjectAsync(client, subject.Type, ct).ConfigureAwait(false);
        if (!accessModel.Current.HasType(subject.Type) || !EngineObjectId.IsValid(subject.Id)
            || (subject.Relation is { } relation && !IsRelationOrPermission(accessModel.Current, subject.Type, relation)))
            throw new RuleViolationException(Codes.InvalidSubject, $"'{subject}' cannot be a subject.");
    }

    private static void RequireId(ResourceRef resource)
    {
        if (!EngineObjectId.IsValid(resource.Id)) throw new RuleViolationException(Codes.InvalidObject, $"'{resource.Id}' cannot be an object's id.");
    }
}
