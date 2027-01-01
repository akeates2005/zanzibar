namespace Poc.Application.Authorization;

/// <summary>
/// A condition the engine checks in the same transaction as a write: at least one relationship matches
/// <paramref name="Filter"/>, or none does.
/// </summary>
public sealed record WritePrecondition(RelationshipFilter Filter, bool MustMatch)
{
    public static WritePrecondition Exists(RelationshipFilter filter) => new(filter, MustMatch: true);

    public static WritePrecondition Absent(RelationshipFilter filter) => new(filter, MustMatch: false);
}

/// <summary>A write was refused, and nothing written, because one of its preconditions did not hold.</summary>
public sealed class WritePreconditionFailedException : Exception
{
    public WritePreconditionFailedException(string message, Exception inner) : base(message, inner) { }

    public WritePreconditionFailedException(string message) : base(message) { }

    public WritePreconditionFailedException() { }
}
