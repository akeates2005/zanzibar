using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Poc.Infrastructure.Deployment;

/// <summary>A deployment that was refused before anything was written. The message is for the operator.</summary>
public sealed class SchemaRefusedException : Exception
{
    public SchemaRefusedException(string message) : base(message) { }

    public SchemaRefusedException(string message, Exception innerException) : base(message, innerException) { }

    public SchemaRefusedException() { }
}

/// <summary>
/// What only the <c>zed</c> tool can check: that the schema is what its source files compile to, and that <c>zed validate
/// --fail-on-warn</c> passes on it and on every team's validation file. It works on a private copy of the folder as it was read,
/// so an edit to the files during the run cannot slip past the checks.
/// </summary>
public sealed class ZedSchemaValidator(string executable = "zed", TimeSpan? timeout = null, string? workRoot = null)
{
    private const string CompiledFile = ".compiled.zed";

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromMinutes(1);

    /// <exception cref="SchemaRefusedException">Validation failed or could not be carried out; the message says why.</exception>
    public async Task ValidateAsync(SchemaFolder folder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var work = Directory.CreateDirectory(Path.Combine(workRoot ?? Path.GetTempPath(), "poc-schema-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            foreach (var (name, content) in folder.Files)
            {
                var copy = Path.Combine(work, name);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                await File.WriteAllBytesAsync(copy, content, ct).ConfigureAwait(false);
            }

            foreach (var file in folder.ValidationFiles)
            {
                var expected = string.Concat(Enumerable.Repeat("../", file.Count(c => c == '/'))) + folder.SchemaName;
                if (!Tests(Encoding.UTF8.GetString(folder.Files[file]), expected))
                    throw new SchemaRefusedException($"Validation file '{file}' does not test '{folder.SchemaName}'. It needs the line 'schemaFile: {expected}'.");
            }

            await RunAsync(work, SchemaFolder.RootFile, ["schema", "compile", SchemaFolder.RootFile, "--out", CompiledFile], ct).ConfigureAwait(false);
            var compiled = await File.ReadAllBytesAsync(Path.Combine(work, CompiledFile), ct).ConfigureAwait(false);
            if (!folder.Schema.AsSpan().SequenceEqual(compiled))
                throw new SchemaRefusedException($"'{folder.SchemaName}' is not what '{SchemaFolder.RootFile}' compiles to. Compile it again: zed schema compile {SchemaFolder.RootFile} --out {folder.SchemaName}");

            foreach (var name in folder.ValidationFiles.Prepend(folder.SchemaName))
                await RunAsync(work, name, ["validate", "--fail-on-warn", name], ct).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>Whether the file points at this schema. A file that also holds a schema of its own is refused by zed (seen on v1.2.1).</summary>
    private static bool Tests(string yaml, string schemaFile) =>
        yaml.Split('\n').Any(l => l.StartsWith("schemaFile:", StringComparison.Ordinal) && l["schemaFile:".Length..].Trim().Trim('"', '\'') == schemaFile);

    private async Task RunAsync(string work, string name, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        using var process = Start(info);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            var report = (await output.ConfigureAwait(false) + await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0) throw new SchemaRefusedException($"'{name}' failed validation:{Environment.NewLine}{report}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SchemaRefusedException($"Validation of '{name}' did not finish within {_timeout}.");
        }
        finally
        {
            // Also after a cancellation: zed must be gone before its directory is deleted.
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private Process Start(ProcessStartInfo info)
    {
        try
        {
            return Process.Start(info) ?? throw new SchemaRefusedException($"Could not start '{executable}'.");
        }
        catch (Win32Exception ex)
        {
            throw new SchemaRefusedException($"'{executable}' could not be started. Install it and put it on the PATH; a schema is never deployed without validation.", ex);
        }
    }
}
