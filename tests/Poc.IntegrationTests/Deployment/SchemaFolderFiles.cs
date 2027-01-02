using System.Diagnostics;
using System.Text.RegularExpressions;
using Poc.Application.Authorization.Schema;

namespace Poc.IntegrationTests.Deployment;

/// <summary>Writes schema folders like the repository's <c>authz</c>: the one that ships, or one made from a schema's text.</summary>
internal static partial class SchemaFolderFiles
{
    public const string Matrix = "core/validation.yaml";
    public const string CommerceRules = "teams/commerce/validation.yaml";
    private const string AssertsNothing = "relationships: \"\"\n";

    private static string Source => Path.Combine(AppContext.BaseDirectory, "authz");

    public static void CopyAllTo(string folder)
    {
        var names = Directory.GetFiles(Source, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Source, f).Replace('\\', '/')).ToList();
        foreach (var expected in new[] { "schema.zed", "root.zed", "core/contract.yaml", Matrix, CommerceRules }) Assert.Contains(expected, names);
        foreach (var name in names) CopyTo(folder, name);
    }

    public static void CopyTo(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(Source, name), target, overwrite: true);
    }

    /// <summary>
    /// Splits a schema into the platform's and each team's file, and compiles them. Existing validation files and team entries
    /// stay; missing ones are written so that they assert and offer nothing.
    /// </summary>
    public static async Task WriteAsync(string folder, string schema)
    {
        Directory.CreateDirectory(Path.Combine(folder, "core"));
        foreach (var file in new[] { "core/contract.yaml", "core/retired-teams.yaml" })
        {
            if (!File.Exists(Path.Combine(folder, file))) CopyTo(folder, file);
        }

        await WriteNewAsync(Path.Combine(folder, Matrix), "schemaFile: ../schema.zed\n" + AssertsNothing);

        var blocks = BlockRegex().Matches(schema);
        Assert.Equal(WithoutSpace(schema), WithoutSpace(string.Concat(blocks.Select(b => b.Value)))); // nothing may be lost in the split
        var imports = new List<string>();
        foreach (var part in blocks.GroupBy(b => SchemaNames.PrefixOf(b.Groups["name"].Value)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var file = part.Key is "" or SchemaNames.PlatformPrefix ? $"core/{(part.Key.Length == 0 ? "core" : part.Key)}.zed" : $"teams/{part.Key}/{part.Key}.zed";
            imports.Add($"import \"{file}\"\n");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            await File.WriteAllTextAsync(Path.Combine(folder, file), string.Join("\n", part.Select(b => b.Value.Trim() + "\n")));
            if (!file.StartsWith("teams/", StringComparison.Ordinal)) continue;
            await WriteNewAsync(Path.Combine(folder, $"teams/{part.Key}/team.yaml"), $"id: team-{part.Key}\nprefix: {part.Key}\n");
            await WriteNewAsync(Path.Combine(folder, $"teams/{part.Key}/validation.yaml"), "schemaFile: ../../schema.zed\n" + AssertsNothing);
        }

        await File.WriteAllTextAsync(Path.Combine(folder, "root.zed"), "use import\n\n" + string.Concat(imports));
        await CompileAsync(folder);
    }

    /// <summary>The platform's definitions and one team's, so that a test names every team there is, whoever else has joined.</summary>
    public static string WithOnlyTeam(string schema, string prefix) =>
        string.Join("\n\n", BlockRegex().Matches(schema).Where(b => SchemaNames.PrefixOf(b.Groups["name"].Value) is var p
            && (p.Length == 0 || p == SchemaNames.PlatformPrefix || p == prefix)).Select(b => b.Value)) + "\n";

    public static async Task CompileAsync(string folder)
    {
        var info = new ProcessStartInfo("zed") { WorkingDirectory = folder, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "schema", "compile", "root.zed", "--out", "schema.zed" }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
    }

    private static async Task WriteNewAsync(string path, string content)
    {
        if (!File.Exists(path)) await File.WriteAllTextAsync(path, content);
    }

    private static string WithoutSpace(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>Comments before a definition stay with it. A block ends at a brace in the first column, or is empty.</summary>
    [GeneratedRegex(@"(?:^//[^\n]*\n|^/\*.*?\*/\s*\n)*^(?:definition|caveat)\s+(?<name>[a-z0-9_/]+)[^\n]*(?:\{\}|\n.*?^\})", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex BlockRegex();
}
