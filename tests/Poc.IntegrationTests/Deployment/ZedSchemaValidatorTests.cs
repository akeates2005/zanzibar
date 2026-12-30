using Poc.Infrastructure.Deployment;

namespace Poc.IntegrationTests.Deployment;

/// <summary>The real <c>zed</c> on private copies of the files. Every test also checks that the copies are gone afterwards.</summary>
public sealed class ZedSchemaValidatorTests : IDisposable
{
    private readonly string _files = Directory.CreateTempSubdirectory("poc-zed-files-").FullName;
    private readonly string _work = Directory.CreateTempSubdirectory("poc-zed-work-").FullName;

    private static CancellationToken Ct => CancellationToken.None;

    private string SchemaPath => Path.Combine(_files, "schema.zed");

    public void Dispose()
    {
        Directory.Delete(_files, recursive: true);
        Directory.Delete(_work, recursive: true);
    }

    private void Copy(string name) => File.Copy(Path.Combine(AppContext.BaseDirectory, "authz", name), Path.Combine(_files, name));

    private void CopyAll()
    {
        foreach (var name in new[] { "schema.zed", "validation.yaml", "roles.validation.yaml" }) Copy(name);
    }

    private async Task ValidateAsync(byte[]? bytes = null, ZedSchemaValidator? validator = null)
    {
        try
        {
            await (validator ?? new ZedSchemaValidator(workRoot: _work)).ValidateAsync(SchemaPath, bytes ?? await File.ReadAllBytesAsync(SchemaPath), Ct);
        }
        finally
        {
            Assert.Empty(Directory.GetFileSystemEntries(_work));
        }
    }

    private async Task<string> RefusedAsync(byte[]? bytes = null, ZedSchemaValidator? validator = null) =>
        (await Assert.ThrowsAsync<SchemaRefusedException>(() => ValidateAsync(bytes, validator))).Message;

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
        var widened = (await File.ReadAllTextAsync(SchemaPath)).Replace("spend = spender + admin", "spend = spender + admin + viewer", StringComparison.Ordinal);

        // The bytes given are what is tested, not the file on disk, which still passes.
        var message = await RefusedAsync(System.Text.Encoding.UTF8.GetBytes(widened));

        Assert.Contains("'roles.validation.yaml' failed validation", message, StringComparison.Ordinal);
        Assert.Contains("commerce/wallet:probe#spend@user:wallet-viewer", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_schema_with_no_validation_file_is_refused()
    {
        Copy("schema.zed");
        Assert.Contains("no validation file", await RefusedAsync(), StringComparison.Ordinal);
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

    [Fact]
    public async Task A_warning_is_a_failure()
    {
        Copy("schema.zed");
        await File.WriteAllTextAsync(Path.Combine(_files, "validation.yaml"), "schemaFile: schema.zed\nrelationships: \"\"\n");
        // zed warns about a permission named after its own type.
        var warned = "definition user {}\n\ndefinition wallet {\n    relation viewer: user\n    permission view_wallet = viewer\n}\n"u8.ToArray();
        Assert.Contains("failed validation", await RefusedAsync(warned), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_tool_is_named()
    {
        CopyAll();
        Assert.Contains("'no-such-zed' could not be started", await RefusedAsync(validator: new("no-such-zed", workRoot: _work)), StringComparison.Ordinal);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")] // sets a Unix file mode
    public async Task A_tool_that_hangs_is_stopped()
    {
        CopyAll();
        var hangs = Path.Combine(_files, "hangs");
        await File.WriteAllTextAsync(hangs, "#!/bin/sh\nexec sleep 60\n");
        File.SetUnixFileMode(hangs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.Contains("did not finish", await RefusedAsync(validator: new(hangs, TimeSpan.FromMilliseconds(300), _work)), StringComparison.Ordinal);
    }
}
