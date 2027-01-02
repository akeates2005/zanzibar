using Poc.Api.Hosting;

namespace Poc.IntegrationTests.Deployment;

/// <summary>The command that writes a team's constants, and the check that a build runs to find an old file.</summary>
public sealed class SchemaConstantsCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("poc-constants-").FullName;

    private static string Schema => Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed");

    private string Out => Path.Combine(_folder, "Commerce.g.cs");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static async Task<(int Code, string Error)> RunAsync(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        return (await SchemaConstantsCommand.RunAsync(arguments, output, error), error.ToString());
    }

    private Task<(int Code, string Error)> CommerceAsync(params string[] more) =>
        RunAsync(["--schema", Schema, "--team", "commerce", "--namespace", "Acme", "--out", Out, .. more]);

    [Fact]
    public async Task The_check_passes_for_what_the_command_wrote_and_fails_for_anything_else()
    {
        Assert.Equal(1, (await CommerceAsync("--check")).Code); // not there yet
        Assert.False(File.Exists(Out));

        Assert.Equal((0, ""), await CommerceAsync());
        Assert.Equal((0, ""), await CommerceAsync("--check"));
        var written = await File.ReadAllTextAsync(Out);
        Assert.Contains("class WalletSchema", written, StringComparison.Ordinal);

        await File.WriteAllTextAsync(Out, written.ReplaceLineEndings("\r\n")); // as Git may check it out on Windows
        Assert.Equal(0, (await CommerceAsync("--check")).Code);

        var edited = written.Replace("\"top_up\"", "\"topup\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Out, edited);
        var (code, error) = await CommerceAsync("--check");
        Assert.Equal(1, code);
        Assert.Contains("without --check", error, StringComparison.Ordinal);
        Assert.Equal(edited, await File.ReadAllTextAsync(Out)); // a check writes nothing
    }

    [Fact]
    public async Task What_it_cannot_do_it_says_and_writes_nothing()
    {
        Assert.Equal(1, (await RunAsync("--schema", Schema, "--team", "nobody", "--namespace", "Acme", "--out", Out)).Code);
        Assert.Equal(1, (await RunAsync("--schema", Path.Combine(_folder, "none.zed"), "--shared", "--namespace", "Acme", "--out", Out)).Code);

        Assert.Equal(2, (await RunAsync()).Code);
        Assert.Equal(2, (await CommerceAsync("--shared")).Code); // a team or the shared types, not both
        Assert.Equal(2, (await RunAsync("--schema", Schema, "--namespace", "Acme", "--out", Out)).Code);
        Assert.Equal(2, (await CommerceAsync("--check", "--check")).Code);
        Assert.Equal(2, (await CommerceAsync("--force")).Code);
        Assert.Equal(2, (await RunAsync("--team", "commerce", "--namespace", "Acme", "--out", Out, "--schema")).Code);
        Assert.False(File.Exists(Out));
    }
}
