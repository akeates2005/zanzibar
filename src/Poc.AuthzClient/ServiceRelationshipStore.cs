using Poc.Application.Authorization;

namespace Poc.AuthzClient;

/// <summary>
/// <see cref="IRelationshipStore"/> over the platform service, for a team's own types. The service takes one structural change at
/// a time, because it checks each against what is stored. So this takes the shapes a projector makes: create an object, move it,
/// add or remove a reference, delete an object. Any other write is refused here, before anything is sent, rather than split into
/// parts that could half happen. Roles are not written here at all: Access Management grants them.
/// </summary>
internal sealed class ServiceRelationshipStore(ServiceConnection service) : IRelationshipStore
{
    private const string Parent = "parent";

    public async Task<string> WriteAsync(IReadOnlyCollection<RelationshipUpdate> updates, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(updates);
        var (path, tuple) = updates.ToArray() switch
        {
            [{ Operation: RelationshipOperation.Touch } add] => ("relationships/write", add.Relationship),
            [{ Operation: RelationshipOperation.Delete } remove] => ("relationships/delete", remove.Relationship),
            [{ Operation: RelationshipOperation.Delete } old, { Operation: RelationshipOperation.Touch } @new] when IsMove(old, @new) => ("relationships/write", @new.Relationship),
            [{ Operation: RelationshipOperation.Touch } @new, { Operation: RelationshipOperation.Delete } old] when IsMove(old, @new) => ("relationships/write", @new.Relationship),
            _ => throw new NotSupportedException("The platform service takes one structural change per write: a tuple, or a move (the old parent out and the new one in)."),
        };
        var answer = await service.AskAsync<WriteResponse>(path, tuple.ToDto(), ct).ConfigureAwait(false);
        return answer.ZedToken is { Length: > 0 } token ? token : throw new AuthorizationUnavailableException(path, "the service returned no ZedToken");
    }

    /// <summary>The service replaces whatever parent the object has, so a move is its new parent alone.</summary>
    private static bool IsMove(RelationshipUpdate old, RelationshipUpdate @new) =>
        old.Relationship.Relation == Parent && @new.Relationship.Relation == Parent && old.Relationship.Resource == @new.Relationship.Resource;

    /// <summary>Everything an object holds, or one exact tuple. The service has no wider delete.</summary>
    public async Task<string?> DeleteAsync(RelationshipFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter switch
        {
            { ResourceId: { } id, Relation: null, Subject: null } =>
                (await service.AskAsync<WriteResponse>("objects/delete", new ObjectDto(filter.ResourceType, id), ct).ConfigureAwait(false)).ZedToken,
            { ResourceId: { } id, Relation: { } relation, Subject: { SubjectId: { } subjectId, SubjectRelation: { } subjectRelation } subject } =>
                await WriteAsync([RelationshipUpdate.Delete(new Relationship(
                    new ResourceRef(filter.ResourceType, id), relation, new SubjectRef(subject.SubjectType, subjectId, subjectRelation.Length == 0 ? null : subjectRelation)))], ct).ConfigureAwait(false),
            _ => throw new NotSupportedException("The platform service deletes one object with everything it holds, or one exact tuple."),
        };
    }

    public async Task<IReadOnlyList<Relationship>> ReadAsync(RelationshipFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var question = new ReadRelationshipsRequest(
            filter.ResourceType, filter.ResourceId, filter.Relation, filter.Subject?.SubjectType, filter.Subject?.SubjectId, filter.Subject?.SubjectRelation);
        var answer = await service.AskAsync<ReadRelationshipsResponse>("relationships/read", question, ct).ConfigureAwait(false);
        return answer.Relationships is null
            ? throw new AuthorizationUnavailableException("relationships/read", "the service gave no list")
            : [.. answer.Relationships.Select(t => t.ToRelationship())];
    }

    public async Task<bool> AnyAsync(RelationshipFilter filter, CancellationToken ct) => (await ReadAsync(filter, ct).ConfigureAwait(false)).Count > 0;
}
