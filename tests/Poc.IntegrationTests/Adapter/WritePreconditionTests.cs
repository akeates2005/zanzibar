using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.IntegrationTests.Fixtures;

namespace Poc.IntegrationTests.Adapter;

/// <summary>What the engine does with a precondition, on which registering another team's object rests.</summary>
[Collection(SpiceDbCollectionDefinition.Name)]
public sealed class WritePreconditionTests(SpiceDbFixture fx)
{
    private static CancellationToken Ct => CancellationToken.None;

    private static string NewId() => $"d-{SpiceDbFixture.Unique()}";

    private static Relationship Parent(string domain, string customer) =>
        new(new ResourceRef(DomainSchema.Type, domain), DomainSchema.Relations.Parent, new SubjectRef(CustomerSchema.Type, customer));

    private static RelationshipFilter AnyParentOf(string domain) =>
        new(DomainSchema.Type, domain, DomainSchema.Relations.Parent);

    private Task<string> WriteIfOrphanAsync(Relationship parent) => fx.Relationships.WriteAsync(
        [RelationshipUpdate.Touch(parent)], [WritePrecondition.Absent(AnyParentOf(parent.Resource.Id))], Ct);

    private async Task<string[]> ParentsAsync(string domain) =>
        (await fx.Relationships.ReadAsync(AnyParentOf(domain), Ct)).Select(r => r.Subject.Id).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Must_not_match_lets_the_first_write_through_and_refuses_a_repeat_and_a_second_parent()
    {
        var domain = NewId();
        await WriteIfOrphanAsync(Parent(domain, "one"));

        await Assert.ThrowsAsync<WritePreconditionFailedException>(() => WriteIfOrphanAsync(Parent(domain, "one")));
        await Assert.ThrowsAsync<WritePreconditionFailedException>(() => WriteIfOrphanAsync(Parent(domain, "two")));

        Assert.Equal(["one"], await ParentsAsync(domain));
    }

    [Fact]
    public async Task Must_match_writes_only_while_the_required_relationship_is_there()
    {
        var domain = NewId();
        var required = NewId();
        var precondition = WritePrecondition.Exists(AnyParentOf(required));

        await Assert.ThrowsAsync<WritePreconditionFailedException>(() => fx.Relationships.WriteAsync(
            [RelationshipUpdate.Touch(Parent(domain, "one"))], [precondition], Ct));
        Assert.Empty(await ParentsAsync(domain));

        await fx.Relationships.WriteAsync([RelationshipUpdate.Touch(Parent(required, "one"))], Ct);
        await fx.Relationships.WriteAsync([RelationshipUpdate.Touch(Parent(domain, "one"))], [precondition], Ct);

        Assert.Equal(["one"], await ParentsAsync(domain));
    }

    [Fact]
    public async Task Of_two_parents_written_at_once_only_one_lands()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var domain = NewId();
            var writes = new[] { WriteIfOrphanAsync(Parent(domain, "one")), WriteIfOrphanAsync(Parent(domain, "two")) };
            try
            {
                await Task.WhenAll(writes);
            }
            catch (Exception ex) when (ex is WritePreconditionFailedException or AuthorizationUnavailableException)
            {
                // The loser. Which way the engine says so is asserted below.
            }

            Assert.Single(await ParentsAsync(domain));
            var loser = Assert.Single(writes, w => w.IsFaulted);
            Assert.IsType<WritePreconditionFailedException>(loser.Exception!.InnerException);
        }
    }

    [Fact]
    public async Task Another_refusal_is_not_reported_as_a_failed_precondition()
    {
        var unknown = new Relationship(new ResourceRef("nonsense", "x"), "parent", new SubjectRef(CustomerSchema.Type, "one"));

        await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => fx.Relationships.WriteAsync(
            [RelationshipUpdate.Touch(unknown)], Ct));
    }
}
