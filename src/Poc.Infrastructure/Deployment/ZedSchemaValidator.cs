using System.ComponentModel;
using System.Diagnostics;

namespace Poc.Infrastructure.Deployment;

/// <summary>A deployment that was refused before anything was written. The message is for the operator.</summary>
public sealed class SchemaRefusedException : Exception
{
    public SchemaRefusedException(string message) : base(message) { }

    public SchemaRefusedException(string message, Exception innerException) : base(message, innerException) { }

    public SchemaRefusedException() { }
}

/// <summary>
/// Runs <c>zed validate --fail-on-warn</c> on a schema and on every <c>*validation.yaml</c> beside it. It works on a private
/// copy made from the bytes that will be deployed, so an edit to the files during the run cannot slip past the checks.
/// </summary>
public sealed class ZedSchemaValidator(string executable = "zed", TimeSpan? timeout = null, string? workRoot = null)
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromMinutes(1);

    /// <exception cref="SchemaRefusedException">Validation failed or could not be carried out; the message says why.</exception>
    public async Task ValidateAsync(string schemaPath, byte[] schema, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaPath);
        ArgumentNullException.ThrowIfNull(schema);
        var directory = Path.GetDirectoryName(Path.GetFullPath(schemaPath))!;
        var schemaName = Path.GetFileName(schemaPath);

        var files = Directory.GetFiles(directory, "*validation.yaml").Order(StringComparer.Ordinal).ToList();
        if (files.Count == 0)
            throw new SchemaRefusedException($"There is no validation file beside '{schemaPath}'. Add one whose name ends in validation.yaml.");

        var work = Directory.CreateDirectory(Path.Combine(workRoot ?? Path.GetTempPath(), "poc-schema-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(work, schemaName), schema, ct).ConfigureAwait(false);
            foreach (var file in files)
            {
                var text = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                if (!Tests(text, schemaName))
                    throw new SchemaRefusedException($"Validation file '{Path.GetFileName(file)}' does not test '{schemaName}'. It needs the line 'schemaFile: {schemaName}'.");
                await File.WriteAllTextAsync(Path.Combine(work, Path.GetFileName(file)), text, ct).ConfigureAwait(false);
            }

            foreach (var name in files.Select(f => Path.GetFileName(f)).Prepend(schemaName))
                await RunAsync(work, name, ct).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>Whether the file points at this schema. A file that also holds a schema of its own is refused by zed (seen on v1.2.1).</summary>
    private static bool Tests(string yaml, string schemaName) =>
        yaml.Split('\n').Any(l => l.StartsWith("schemaFile:", StringComparison.Ordinal) && l["schemaFile:".Length..].Trim().Trim('"', '\'') == schemaName);

    private async Task RunAsync(string work, string name, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "validate", "--fail-on-warn", name }) info.ArgumentList.Add(argument);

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
