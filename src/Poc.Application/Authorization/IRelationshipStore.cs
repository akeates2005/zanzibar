namespace Poc.Application.Authorization;

/// <summary>
/// Read access to tuples. Listings of grants and group membership use this and nothing more, so the compiler, not
/// convention, guarantees that a read-side service cannot write a tuple.
/// </summary>
public interface IRelationshipReader
{
    Task<IReadOnlyList<Relationship>> ReadAsync(RelationshipFilter filter, CancellationToken ct);

    /// <summary>Whether at least one tuple matches, without reading the rest.</summary>
    Task<bool> AnyAsync(RelationshipFilter filter, CancellationToken ct);
}

/// <summary>
/// Reads and writes tuples. Only the projector and the grant commands may call the write methods; Commerce code
/// never does (PRD rule 6), and an architecture test lists every type allowed to depend on this interface.
/// </summary>
public interface IRelationshipStore : IRelationshipReader
{
    /// <summary>Applies all updates atomically in one request and returns the ZedToken for the write.</summary>
    Task<string> WriteAsync(IReadOnlyCollection<RelationshipUpdate> updates, CancellationToken ct);

    /// <summary>Deletes every match (looping over partial deletions).</summary>
    /// <returns>The last ZedToken, or <c>null</c> when nothing matched and the store gave none.</returns>
    Task<string?> DeleteAsync(RelationshipFilter filter, CancellationToken ct);
}

/// <summary>
/// A store that can make a write depend on what is stored when it arrives. Only the platform service needs it, and only the
/// engine offers it: a team's program reaches the engine through that service, which decides the preconditions itself.
/// </summary>
public interface IConditionalRelationshipStore : IRelationshipStore
{
    /// <summary>As <see cref="IRelationshipStore.WriteAsync"/>, if every precondition holds at the moment of the write.</summary>
    /// <exception cref="PreconditionFailedException">One did not, and nothing was written.</exception>
    Task<string> WriteAsync(IReadOnlyCollection<RelationshipUpdate> updates, IReadOnlyCollection<RelationshipPrecondition> preconditions, CancellationToken ct);
}
