namespace Poc.Application.Authorization;

/// <summary>What must be true of the stored tuples at the moment of a write: at least one tuple matches the filter, or none does.</summary>
public sealed record RelationshipPrecondition(RelationshipFilter Filter, bool MustMatch)
{
    public static RelationshipPrecondition Holds(Relationship tuple)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        var subject = new SubjectFilter(tuple.Subject.Type, tuple.Subject.Id, tuple.Subject.Relation ?? string.Empty);
        return new(new RelationshipFilter(tuple.Resource.Type, tuple.Resource.Id, tuple.Relation, subject), MustMatch: true);
    }

    public static RelationshipPrecondition None(RelationshipFilter filter) => new(filter, MustMatch: false);
}

/// <summary>Something a write relied on changed before it arrived. Nothing was written; asking again decides afresh.</summary>
public sealed class PreconditionFailedException(string message, Exception inner) : Exception(message, inner);
