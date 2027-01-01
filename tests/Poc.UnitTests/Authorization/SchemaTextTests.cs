using Poc.Application.Authorization.Schema;

namespace Poc.UnitTests.Authorization;

/// <summary>What the reader makes of the text. That it agrees with the engine is an integration test (<c>SchemaReflectionTests</c>).</summary>
public sealed class SchemaTextTests
{
    private static string[] Arrows(string rule) => SchemaText.Parse($"definition t {{\n\tpermission p = {rule}\n\trelation after: user\n}}")
        .Definitions.Single().Permissions.Single().Arrows.Select(a => $"{a.Relation}->{a.Target}").ToArray();

    [Theory]
    [InlineData("viewer + admin", "")]
    [InlineData("parent->view", "parent->view")]
    [InlineData("(viewer + parent->view & other->use) - nil", "parent->view other->use")]
    [InlineData("parent.any(view) + parent.all(admin)", "parent->view parent->admin")]
    [InlineData("parent . any ( view )", "parent->view")]
    [InlineData("parent /* -> */ -> // no\n view", "parent->view")]
    public void Every_kind_of_arrow_is_found(string rule, string expected) =>
        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), Arrows(rule));

    [Theory]
    [InlineData("parent.some(view)")]
    [InlineData("parent->other->view")]
    [InlineData("parent->")]
    [InlineData("viewer | admin")]
    [InlineData("viewer ? admin")]
    public void A_rule_that_is_not_understood_is_an_error(string rule) => Assert.Throws<FormatException>(() => Arrows(rule));

    [Theory]
    [InlineData("definition t {")]
    [InlineData("definition t { nonsense }")]
    [InlineData("something else {}")]
    [InlineData("definition t {} /* open")]
    [InlineData("definition t {\n\trelation r: user:viewer\n}")]
    [InlineData("caveat c(a string) {\n\ta == \"open\n}")]
    public void Text_that_is_not_understood_is_an_error(string text) => Assert.Throws<FormatException>(() => SchemaText.Parse(text));

    [Fact]
    public void A_name_inside_a_comment_or_a_caveats_string_is_not_a_declaration()
    {
        var names = SchemaText.DeclaredNames("""
            use import
            import "core/other.zed"
            // definition hidden/a {}
            /* definition hidden/b {} */
            partial shared {
                relation viewer: user
            }
            caveat team/c(a string) {
                a != "} definition hidden/d {}" && a != '\'} definition hidden/e {}' && a != <QQQ>"} definition hidden/f {}<QQQ>
            }
            definition team/t {
                ...shared
            }
            """.Replace("<QQQ>", "\"\"\"", StringComparison.Ordinal));

        Assert.Equal(["team/c", "team/t"], names);
    }
}
