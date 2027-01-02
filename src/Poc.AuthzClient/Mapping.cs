using Poc.Application.Authorization;

namespace Poc.AuthzClient;

internal static class Mapping
{
    public static ObjectDto ToDto(this ResourceRef resource) => new(resource.Type, resource.Id);

    public static SubjectDto ToDto(this SubjectRef subject) => new(subject.Type, subject.Id, subject.Relation);

    public static RelationshipDto ToDto(this Relationship tuple) => new(tuple.Resource.ToDto(), tuple.Relation, tuple.Subject.ToDto());

    public static Relationship ToRelationship(this RelationshipDto dto) =>
        dto is { Resource: { Type: { } type, Id: { } id }, Relation: { } relation, Subject: { Type: { } subjectType, Id: { } subjectId } subject }
            ? new(new ResourceRef(type, id), relation, new SubjectRef(subjectType, subjectId, string.IsNullOrEmpty(subject.Relation) ? null : subject.Relation))
            : throw new AuthorizationUnavailableException("relationships/read", "the service gave a tuple with a part missing");
}
