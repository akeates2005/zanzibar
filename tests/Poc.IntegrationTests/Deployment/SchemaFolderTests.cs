using Poc.Infrastructure.Deployment;

namespace Poc.IntegrationTests.Deployment;

/// <summary>Reading the folder that holds a schema: everything must be where it belongs and be understood.</summary>
public sealed class SchemaFolderTests : IDisposable
{
    private readonly string _files = Directory.CreateTempSubdirectory("poc-folder-").FullName;

    public SchemaFolderTests() => SchemaFolderFiles.CopyAllTo(_files);

    public void Dispose() => Directory.Delete(_files, recursive: true);

    private async Task WriteAsync(string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_files, name))!);
        await File.WriteAllTextAsync(Path.Combine(_files, name), content);
    }

    private Task<SchemaFolder> ReadAsync() => SchemaFolder.ReadAsync(Path.Combine(_files, "schema.zed"), CancellationToken.None);

    private async Task<string> RefusedAsync()
    {
        var folder = await ReadAsync();
        return Assert.Throws<SchemaRefusedException>(() => folder.Parse()).Message;
    }

    [Fact]
    public async Task The_folder_that_ships_is_understood()
    {
        var (schema, ownership, sources) = (await ReadAsync()).Parse();

        Assert.Contains(schema.Definitions, d => d.Name == "commerce/wallet");
        Assert.Equal(["admin", "support_view"], ownership.Contract["customer"]);
        Assert.Contains(ownership.Teams, t => t.Prefix == "commerce");
        Assert.Contains(sources, s => s is { Path: "core/core.zed", Team: null });
        Assert.Contains(sources, s => s is { Path: "teams/commerce/commerce.zed", Team: "commerce" });
    }

    [Fact]
    public async Task Every_part_of_a_teams_entry_is_read()
    {
        await WriteAsync("teams/commerce/team.yaml", """
            id: team-0001
            prefix: commerce
            owners: [alice]
            clients: [commerce-api]
            deployers: [commerce-ci]
            exports:
              commerce/wallet: [spend, view]
            uses: [shipping/parcel]
            """);

        var team = (await ReadAsync()).Parse().Ownership.Teams.Single(t => t.Prefix == "commerce");

        Assert.Equal("team-0001", team.Id);
        Assert.Equal(["alice"], team.Owners);
        Assert.Equal(["commerce-api"], team.Clients);
        Assert.Equal(["commerce-ci"], team.Deployers);
        Assert.Equal(["spend", "view"], team.Exports["commerce/wallet"]);
        Assert.Equal(["shipping/parcel"], team.Uses);
    }

    [Theory]
    [InlineData("prefix: commerce\nexport:\n  commerce/wallet: [spend]\n", "'teams/commerce/team.yaml' cannot be read")] // misspelt
    [InlineData("prefix: commerce\nclients: [a]\nclients: [b]\n", "'teams/commerce/team.yaml' cannot be read")]
    [InlineData("prefix: [\n", "'teams/commerce/team.yaml' cannot be read")]
    [InlineData("", "'teams/commerce/team.yaml' is empty")]
    [InlineData("prefix: shipping\n", "gives the prefix 'shipping', but its folder is 'commerce'")]
    [InlineData("owners: []\n", "gives the prefix '', but its folder is 'commerce'")]
    public async Task A_teams_entry_that_is_not_understood_is_refused(string content, string expected)
    {
        await WriteAsync("teams/commerce/team.yaml", content);
        Assert.Contains(expected, await RefusedAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("team.yaml")]
    [InlineData("validation.yaml")]
    [InlineData("commerce.zed")]
    public async Task A_team_folder_needs_all_its_files(string missing)
    {
        File.Delete(Path.Combine(_files, "teams", "commerce", missing));
        Assert.Contains($"Team folder 'commerce' has no '{missing}'", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stray.zed")]
    [InlineData("teams/stray.zed")]
    [InlineData("teams/commerce/deeper/stray.zed")]
    public async Task A_schema_file_outside_the_layout_is_refused(string path)
    {
        await WriteAsync(path, "definition commerce/stray {}\n");
        Assert.Contains($"'{path}' is in neither 'core' nor a team's folder", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_root_file_may_only_import()
    {
        await File.AppendAllTextAsync(Path.Combine(_files, "root.zed"), "\ndefinition extra {}\n");
        Assert.Contains("'root.zed' may only import, but it declares 'extra'", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_file_that_is_not_understood_is_named()
    {
        await WriteAsync("core/core.zed", "nonsense\n");
        Assert.Contains("'core/core.zed' cannot be read: Line 1 of the schema has an unexpected 'nonsense'", await RefusedAsync(), StringComparison.Ordinal);
    }
}
