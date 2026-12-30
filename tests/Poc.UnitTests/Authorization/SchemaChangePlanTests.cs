using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;

namespace Poc.UnitTests.Authorization;

public sealed class SchemaChangePlanTests
{
    private const string LiveText = """
        definition team/group {
            relation owner: customer | platform
            permission manage = owner->assist
            permission every = owner.all(audit)
            permission some = owner.any(review)
        }
        """;

    private static readonly byte[] File = "definition user {}"u8.ToArray();

    private static SchemaDifference Of(SchemaDifferenceKind kind, string? member = null, string owner = "team/thing") =>
        new(kind, owner, member, $"{kind} {owner} {member}", kind == SchemaDifferenceKind.TypeAdded ? new ReflectedDefinition(owner, [], []) : null);

    private static bool NeedsApproval(params SchemaDifference[] differences) => SchemaChangePlan.Create(LiveText, [], differences).NeedsApproval;

    [Theory]
    [InlineData(SchemaDifferenceKind.TypeAdded, null)]
    [InlineData(SchemaDifferenceKind.CaveatAdded, null)]
    [InlineData(SchemaDifferenceKind.RelationAdded, "helper")]
    [InlineData(SchemaDifferenceKind.PermissionAdded, "archive")]
    public void New_items_are_safe(SchemaDifferenceKind kind, string? member) => Assert.False(NeedsApproval(Of(kind, member)));

    [Theory]
    [InlineData(SchemaDifferenceKind.Other)]
    [InlineData(SchemaDifferenceKind.TypeRemoved)]
    [InlineData(SchemaDifferenceKind.RelationRemoved)]
    [InlineData(SchemaDifferenceKind.PermissionRemoved)]
    [InlineData((SchemaDifferenceKind)999)] // a kind nobody has thought about
    public void Everything_else_needs_approval(SchemaDifferenceKind kind) => Assert.True(NeedsApproval(Of(kind, "x")));

    [Theory]
    [InlineData("assist")]
    [InlineData("audit")]
    [InlineData("review")]
    public void A_new_name_that_a_live_arrow_already_follows_needs_approval(string name)
    {
        Assert.True(NeedsApproval(Of(SchemaDifferenceKind.PermissionAdded, name)));
        Assert.True(NeedsApproval(Of(SchemaDifferenceKind.RelationAdded, name)));
    }

    [Theory]
    [InlineData("assist_more")]
    [InlineData("ssist")]
    [InlineData("owner")]
    public void A_name_that_only_resembles_a_followed_one_is_safe(string name) =>
        Assert.False(NeedsApproval(Of(SchemaDifferenceKind.PermissionAdded, name)));

    [Fact]
    public void One_risky_change_among_safe_ones_is_enough_and_is_the_one_marked()
    {
        var plan = SchemaChangePlan.Create(LiveText, [], [Of(SchemaDifferenceKind.TypeAdded), Of(SchemaDifferenceKind.Other, "spend")]);

        Assert.True(plan.NeedsApproval);
        Assert.Equal([false, true], plan.Changes.Select(c => c.NeedsApproval));
    }

    [Fact]
    public void What_the_result_would_lack_follows_from_the_live_schema_and_the_differences()
    {
        var live = SchemaRequirements.Types.Select(t => new ReflectedDefinition(t, [], [])).ToList();
        var before = SchemaChangePlan.Create("", live, []).Missing;
        Assert.Contains("permission 'spend' on 'commerce/wallet'", before);
        Assert.Contains("relation 'viewer' on 'commerce/wallet'", before);

        var after = SchemaChangePlan.Create("", live,
        [
            Of(SchemaDifferenceKind.PermissionAdded, "spend", "commerce/wallet"),
            Of(SchemaDifferenceKind.RelationAdded, "viewer", "commerce/wallet"),
            Of(SchemaDifferenceKind.TypeRemoved, owner: "customer"),
        ]).Missing;
        Assert.DoesNotContain("permission 'spend' on 'commerce/wallet'", after);
        Assert.DoesNotContain("relation 'viewer' on 'commerce/wallet'", after);
        Assert.Contains("type 'customer'", after);
    }

    [Fact]
    public void The_approval_code_changes_with_the_address_the_live_schema_and_each_byte_of_the_file()
    {
        var code = SchemaApproval.CodeFor("http://a:1", "live", File);
        var edited = File.ToArray();
        edited[^1] ^= 1;

        Assert.Equal(code, SchemaApproval.CodeFor("http://a:1", "live", File));
        Assert.NotEqual(code, SchemaApproval.CodeFor("http://b:1", "live", File));
        Assert.NotEqual(code, SchemaApproval.CodeFor("http://a:1", "live2", File));
        Assert.NotEqual(code, SchemaApproval.CodeFor("http://a:1", null, File));
        Assert.NotEqual(code, SchemaApproval.CodeFor("http://a:1", "live", edited));
        // Text that moves from one part to the next is a different deployment.
        Assert.NotEqual(SchemaApproval.CodeFor("ab", "c", File), SchemaApproval.CodeFor("a", "bc", File));
    }
}
