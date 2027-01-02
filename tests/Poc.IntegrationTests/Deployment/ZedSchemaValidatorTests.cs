using Poc.Infrastructure.Deployment;

namespace Poc.IntegrationTests.Deployment;

/// <summary>The real <c>zed</c> on private copies of the files. Every test also checks that the copies are gone afterwards.</summary>
public sealed class ZedSchemaValidatorTests : IDisposable
{
    private const string Spend = "permission spend = spender + admin";

    private readonly string _files = Directory.CreateTempSubdirectory("poc-zed-files-").FullName;
    private readonly string _work = Directory.CreateTempSubdirectory("poc-zed-work-").FullName;

    private static CancellationToken Ct => CancellationToken.None;

    private string SchemaPath => Path.Combine(_files, "schema.zed");

    private string CommercePath => Path.Combine(_files, "teams", "commerce", "commerce.zed");

    public void Dispose()
    {
        Directory.Delete(_files, recursive: true);
        Directory.Delete(_work, recursive: true);
    }

    private void CopyAll() => SchemaFolderFiles.CopyAllTo(_files);

    private async Task ValidateAsync(ZedSchemaValidator? validator = null, SchemaFolder? folder = null)
    {
        try
        {
            await (validator ?? new ZedSchemaValidator(workRoot: _work)).ValidateAsync(folder ?? await SchemaFolder.ReadAsync(SchemaPath, Ct), Ct);
        }
        finally
        {
            Assert.Empty(Directory.GetFileSystemEntries(_work));
        }
    }

    private async Task<string> RefusedAsync(ZedSchemaValidator? validator = null, SchemaFolder? folder = null) =>
        (await Assert.ThrowsAsync<SchemaRefusedException>(() => ValidateAsync(validator, folder))).Message;

    private async Task WidenSpendAsync() =>
        await File.WriteAllTextAsync(CommercePath, (await File.ReadAllTextAsync(CommercePath)).Replace(Spend, Spend + " + viewer", StringComparison.Ordinal));

    [Fact]
    public async Task The_schema_and_validation_files_that_ship_pass()
    {
        CopyAll();
        await ValidateAsync();
    }

    [Fact]
    public async Task A_schema_that_lets_wallet_viewers_spend_fails_and_the_failure_is_shown()
    {
        CopyAll();
        await WidenSpendAsync();
        await SchemaFolderFiles.CompileAsync(_files);
        var widened = await SchemaFolder.ReadAsync(SchemaPath, Ct);
        CopyAll(); // what was read is what is tested, not the files on disk, which pass again

        var message = await RefusedAsync(folder: widened);

        Assert.Contains("'teams/commerce/validation.yaml' failed validation", message, StringComparison.Ordinal);
        Assert.Contains("commerce/wallet:probe#spend@user:wallet-viewer", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_schema_that_its_source_files_do_not_compile_to_is_refused()
    {
        CopyAll();
        await WidenSpendAsync();
        Assert.Contains("'schema.zed' is not what 'root.zed' compiles to", await RefusedAsync(), StringComparison.Ordinal);

        CopyAll();
        await File.AppendAllTextAsync(SchemaPath, "\ndefinition commerce/extra {}\n");
        Assert.Contains("'schema.zed' is not what 'root.zed' compiles to", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Source_files_that_do_not_compile_are_refused()
    {
        CopyAll();
        await File.AppendAllTextAsync(CommercePath, "definition commerce/broken {\n    relation parent\n}\n");
        Assert.Contains("'root.zed' failed validation", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("root.zed")]
    [InlineData("core/contract.yaml")]
    [InlineData("core/validation.yaml")]
    [InlineData("core/retired-teams.yaml")]
    public async Task A_schema_without_the_rest_of_its_folder_is_refused(string missing)
    {
        CopyAll();
        File.Delete(Path.Combine(_files, missing));
        Assert.Contains($"There is no '{missing}'", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("schemaFile: other.zed\n")]
    [InlineData("relationships: \"\"\n")]
    [InlineData("# schemaFile: schema.zed\n")]
    public async Task A_validation_file_for_another_schema_is_refused_by_name(string content)
    {
        CopyAll();
        await File.WriteAllTextAsync(Path.Combine(_files, "team.validation.yaml"), content);
        Assert.Contains("'team.validation.yaml' does not test 'schema.zed'", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("schemaFile: schema.zed\n")]          // the team folder's own file, if there were one
    [InlineData("schemaFile: ../../../schema.zed\n")] // one folder too high
    [InlineData("schemaFile: ../../root.zed\n")]      // the sources, not the bytes being deployed
    public async Task A_team_folders_validation_file_must_point_at_the_schema_being_deployed(string content)
    {
        CopyAll();
        Directory.CreateDirectory(Path.Combine(_files, "teams", "logistics"));
        await File.WriteAllTextAsync(Path.Combine(_files, "teams", "logistics", "validation.yaml"), content);

        var message = await RefusedAsync();

        Assert.Contains("'teams/logistics/validation.yaml' does not test 'schema.zed'", message, StringComparison.Ordinal);
        Assert.Contains("'schemaFile: ../../schema.zed'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_warning_is_a_failure()
    {
        // zed warns about a permission named after its own type.
        await SchemaFolderFiles.WriteAsync(_files, "definition user {}\n\ndefinition wallet {\n    relation viewer: user\n    permission view_wallet = viewer\n}\n");
        Assert.Contains("'schema.zed' failed validation", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_tool_is_named()
    {
        CopyAll();
        Assert.Contains("'no-such-zed' could not be started", await RefusedAsync(new("no-such-zed", workRoot: _work)), StringComparison.Ordinal);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")] // sets a Unix file mode
    public async Task A_tool_that_hangs_is_stopped()
    {
        CopyAll();
        var hangs = Path.Combine(_files, "hangs");
        await File.WriteAllTextAsync(hangs, "#!/bin/sh\nexec sleep 60\n");
        File.SetUnixFileMode(hangs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.Contains("did not finish", await RefusedAsync(new(hangs, TimeSpan.FromMilliseconds(300), _work)), StringComparison.Ordinal);
    }
}
