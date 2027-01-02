using Poc.Application.Authorization.Schema;

namespace Poc.Api.Hosting;

/// <summary>
/// <c>Poc.Api schema-constants --schema &lt;path&gt; --team &lt;prefix&gt;|--shared --namespace &lt;name&gt; --out &lt;path&gt; [--check]</c>: writes the C#
/// constants for one team's types, or for the shared ones. With <c>--check</c> it writes nothing and fails when the file is not
/// what the schema gives. It needs no engine.
/// </summary>
public static class SchemaConstantsCommand
{
    public const string Verb = "schema-constants";

    private const string Usage = $"Usage: {Verb} --schema <path> --team <prefix>|--shared --namespace <name> --out <path> [--check]";

    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (Parse(arguments) is not { } request)
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return EngineCommand.BadUsage;
        }

        try
        {
            var schema = await File.ReadAllTextAsync(request.Schema, ct).ConfigureAwait(false);
            var constants = SchemaConstants.Generate(schema, request.Prefix, request.Namespace);
            if (!request.CheckOnly)
            {
                await File.WriteAllTextAsync(request.Out, constants, ct).ConfigureAwait(false);
                await output.WriteLineAsync($"Wrote {request.Out}").ConfigureAwait(false);
                return EngineCommand.Succeeded;
            }

            // Line endings may differ with how Git checked the file out.
            if (File.Exists(request.Out)
                && (await File.ReadAllTextAsync(request.Out, ct).ConfigureAwait(false)).ReplaceLineEndings("\n") == constants)
            {
                await output.WriteLineAsync($"{request.Out} is up to date.").ConfigureAwait(false);
                return EngineCommand.Succeeded;
            }

            await error.WriteLineAsync($"{request.Out} is not what the schema gives. Run the same command without --check.").ConfigureAwait(false);
            return EngineCommand.Refused;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return EngineCommand.Refused;
        }
    }

    /// <summary>Every option at most once and nothing else, or <c>null</c>.</summary>
    private static Request? Parse(IReadOnlyList<string> arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Count; i++)
        {
            var name = arguments[i];
            var isFlag = name is "--check" or "--shared";
            if (!isFlag && name is not ("--schema" or "--team" or "--namespace" or "--out")) return null;
            var value = isFlag ? name : ++i < arguments.Count ? arguments[i] : "";
            if (value.Length == 0 || !values.TryAdd(name, value)) return null;
        }

        return values.TryGetValue("--schema", out var schema) && values.TryGetValue("--namespace", out var ns) && values.TryGetValue("--out", out var path)
            && values.ContainsKey("--team") != values.ContainsKey("--shared")
            ? new Request(schema, values.GetValueOrDefault("--team", ""), ns, path, values.ContainsKey("--check"))
            : null;
    }

    private sealed record Request(string Schema, string Prefix, string Namespace, string Out, bool CheckOnly);
}
