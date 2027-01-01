using Poc.Application.Access;
using Poc.Application.Authorization.Schema;

namespace Poc.UnitTests.Authorization;

/// <summary>Preserve mode serves only when the deployed schema holds everything this application's constants name.</summary>
public sealed class SchemaRequirementsTests
{
    private static readonly string SchemaText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed"));

    private static IReadOnlyList<string> GapsIn(string schema) => SchemaRequirements.MissingFrom(AccessModel.FromSchema(SchemaModel.Parse(schema).Definitions));

    private static string Without(string text)
    {
        Assert.Contains(text, SchemaText, StringComparison.Ordinal);
        return SchemaText.Replace(text, "", StringComparison.Ordinal);
    }

    [Fact]
    public void The_schema_in_the_repository_meets_every_requirement() => Assert.Empty(GapsIn(SchemaText));

    [Fact]
    public void Every_application_type_is_required_so_a_new_constants_class_cannot_be_forgotten() =>
        Assert.Equal(SchemaModel.Load().ApplicationTypes, SchemaRequirements.Types.Order(StringComparer.Ordinal));

    [Fact]
    public void A_missing_permission_is_named_with_its_type() =>
        Assert.Equal(["permission 'create_wallet' on 'commerce/domain'"], GapsIn(Without("permission create_wallet = admin")));

    [Fact]
    public void A_missing_relation_is_named_with_its_type() =>
        Assert.Equal(["relation 'member' on 'group'"], GapsIn(Without("relation member: user | group#member")));

    [Fact]
    public void A_missing_type_is_one_gap() => Assert.Contains("type 'user'", GapsIn(Without("definition user {}")));

    [Fact]
    public void Other_teams_types_are_not_a_gap() => Assert.Empty(GapsIn(SchemaText + "\ndefinition billing/invoice {\n    relation parent: customer\n}\n"));

    [Fact]
    public void User_is_the_only_type_that_cannot_hold_tuples() =>
        Assert.Equal(["user"], SchemaRequirements.Types.Except(SchemaRequirements.TypesWithRelations));
}
