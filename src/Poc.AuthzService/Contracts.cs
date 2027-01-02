namespace Poc.AuthzService;

// Every question is a POST: a type such as `billing/wallet` holds a slash, and ids should stay out of URLs, which get logged.

public sealed record ObjectDto(string? Type, string? Id);

public sealed record SubjectDto(string? Type, string? Id, string? Relation = null);

/// <param name="Subject">Who the question is about.</param>
/// <param name="Resource">The object.</param>
/// <param name="Permissions">Permissions, never relations. At most 100.</param>
/// <param name="ZedToken">From a write: the answer then includes that write. Without one the answer is fully consistent.</param>
public sealed record CheckRequest(SubjectDto? Subject, ObjectDto? Resource, IReadOnlyList<string>? Permissions, string? ZedToken = null);

/// <param name="Permissions">An entry for every permission asked about.</param>
public sealed record CheckResponse(IReadOnlyDictionary<string, bool> Permissions);

public sealed record LookupResourcesRequest(SubjectDto? Subject, string? ResourceType, string? Permission, string? ZedToken = null);

public sealed record LookupResourcesResponse(IReadOnlyList<string> Ids);

public sealed record LookupSubjectsRequest(ObjectDto? Resource, string? Permission, string? SubjectType, string? ZedToken = null);

public sealed record LookupSubjectsResponse(IReadOnlyList<string> Ids);

public sealed record RelationshipDto(ObjectDto? Resource, string? Relation, SubjectDto? Subject);

/// <param name="ResourceType">One of the caller's own types.</param>
/// <param name="ResourceId">Any object when left out.</param>
/// <param name="Relation">Any relation when left out.</param>
/// <param name="SubjectType">Any subject when left out.</param>
/// <param name="SubjectId">Needs a subject type.</param>
/// <param name="SubjectRelation">Needs a subject type. Empty means a subject without a relation.</param>
public sealed record ReadRelationshipsRequest(
    string? ResourceType, string? ResourceId = null, string? Relation = null, string? SubjectType = null, string? SubjectId = null, string? SubjectRelation = null);

public sealed record ReadRelationshipsResponse(IReadOnlyList<RelationshipDto> Relationships);

/// <param name="ZedToken">Send it with a later question to be sure the answer includes this write. Null when there was nothing to remove.</param>
public sealed record WriteResponse(string? ZedToken);
