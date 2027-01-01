using Poc.Domain.Common;

namespace Poc.Domain.Platform;

// Another team's objects. The platform holds no record of them beyond these messages: their place in the hierarchy is the
// `parent` tuple, which the projector writes like any other structural tuple.
public sealed record ObjectRegistered(string ObjectType, string ObjectId, string ParentType, string ParentId) : IDomainEvent;

public sealed record ObjectRemoved(string ObjectType, string ObjectId) : IDomainEvent;
