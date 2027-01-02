using System.Text;
using Poc.Application.Authorization.Schema;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Poc.Infrastructure.Deployment;

/// <summary>
/// Everything a deployment reads from the schema's folder, read once: what is checked is then what is deployed, whatever
/// happens to the files meanwhile. The layout is <c>root.zed</c>, <c>core/</c> and <c>teams/&lt;prefix&gt;/</c> (DECISIONS.md, "Schema
/// split into shared and per-team folders").
/// </summary>
public sealed class SchemaFolder
{
    public const string RootFile = "root.zed";
    public const string ContractFile = "core/contract.yaml";
    public const string MatrixFile = "core/validation.yaml";
    public const string RetiredFile = "core/retired-teams.yaml";
    private const string ValidationSuffix = "validation.yaml";

    private readonly SortedDictionary<string, byte[]> _files;

    private SchemaFolder(string schemaName, SortedDictionary<string, byte[]> files)
    {
        SchemaName = schemaName;
        _files = files;
    }

    /// <summary>The compiled schema's file name, such as <c>schema.zed</c>.</summary>
    public string SchemaName { get; }

    /// <summary>The compiled schema, exactly as it would be deployed.</summary>
    public byte[] Schema => _files[SchemaName];

    public string Text => Encoding.UTF8.GetString(Schema);

    /// <summary>Every schema and YAML file by its path from the folder, with <c>/</c> between the parts.</summary>
    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public IEnumerable<string> ValidationFiles => _files.Keys.Where(f => f.EndsWith(ValidationSuffix, StringComparison.Ordinal));

    public static async Task<SchemaFolder> ReadAsync(string schemaPath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaPath);
        var full = Path.GetFullPath(schemaPath);
        var name = Path.GetFileName(full);
        var folder = Path.GetDirectoryName(full)!;
        // First, so that a wrong path is reported as that, and never leads to reading a large unrelated folder.
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal) { [name] = await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false) };
        foreach (var required in new[] { RootFile, ContractFile, MatrixFile, RetiredFile })
        {
            if (!File.Exists(Path.Combine(folder, required)))
                throw new SchemaRefusedException($"There is no '{required}' beside '{schemaPath}'. A schema is deployed from its whole folder, so that the rules between teams can be checked.");
        }

        foreach (var path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".zed", StringComparison.Ordinal) || f.EndsWith(".yaml", StringComparison.Ordinal)))
        {
            var relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (relative != name) files[relative] = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }

        return new SchemaFolder(name, files);
    }

    /// <exception cref="SchemaRefusedException">A file is missing, misplaced or not understood.</exception>
    public (SchemaText Schema, SchemaOwnership Ownership, IReadOnlyList<SchemaSource> Sources) Parse()
    {
        var sources = new List<SchemaSource>();
        foreach (var path in _files.Keys.Where(f => f.EndsWith(".zed", StringComparison.Ordinal) && f != SchemaName))
        {
            var declares = Understand(path, SchemaText.DeclaredNames);
            switch (path.Split('/'))
            {
                case [RootFile]:
                    if (declares.Count > 0) throw new SchemaRefusedException($"'{RootFile}' may only import, but it declares '{declares[0]}'.");
                    break;
                case ["core", _]:
                    sources.Add(new SchemaSource(path, null, declares));
                    break;
                case ["teams", var team, _]:
                    sources.Add(new SchemaSource(path, team, declares));
                    break;
                default:
                    throw new SchemaRefusedException($"'{path}' is in neither 'core' nor a team's folder.");
            }
        }

        var teams = _files.Keys.Select(f => f.Split('/')).Where(p => p is ["teams", _, _, ..]).Select(p => p[1]).Distinct().Select(Team).ToList();
        var contract = Yaml<ContractYaml>(ContractFile);
        return (
            Understand(SchemaName, SchemaText.Parse),
            new SchemaOwnership(ReadOnly(contract.Permissions), teams, Yaml<RetiredYaml>(RetiredFile).Teams ?? []),
            sources);
    }

    private TeamEntry Team(string folder)
    {
        foreach (var file in new[] { "team.yaml", ValidationSuffix, $"{folder}.zed" })
        {
            if (!_files.ContainsKey($"teams/{folder}/{file}")) throw new SchemaRefusedException($"Team folder '{folder}' has no '{file}'.");
        }

        var path = $"teams/{folder}/team.yaml";
        var entry = Yaml<TeamYaml>(path);
        if (entry.Prefix != folder) throw new SchemaRefusedException($"'{path}' gives the prefix '{entry.Prefix}', but its folder is '{folder}'.");
        return new TeamEntry(entry.Id ?? "", folder, entry.Owners ?? [], entry.Clients ?? [], entry.Deployers ?? [], ReadOnly(entry.Exports), entry.Uses ?? []);
    }

    private static Dictionary<string, IReadOnlyList<string>> ReadOnly(Dictionary<string, List<string>>? permissions) =>
        (permissions ?? []).ToDictionary(p => p.Key, p => (IReadOnlyList<string>)(p.Value ?? []), StringComparer.Ordinal);

    private T Understand<T>(string path, Func<string, T> read)
    {
        try
        {
            return read(Encoding.UTF8.GetString(_files[path]));
        }
        catch (FormatException ex)
        {
            throw new SchemaRefusedException($"'{path}' cannot be read: {ex.Message}", ex);
        }
    }

    /// <summary>A key that is unknown or given twice is an error, so that a misspelt one is not taken for an empty list.</summary>
    private T Yaml<T>(string path) where T : class
    {
        try
        {
            return new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).WithDuplicateKeyChecking().Build()
                .Deserialize<T>(Encoding.UTF8.GetString(_files[path])) ?? throw new SchemaRefusedException($"'{path}' is empty.");
        }
        catch (YamlException ex)
        {
            throw new SchemaRefusedException($"'{path}' cannot be read at line {ex.Start.Line}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
    }

    private sealed class ContractYaml
    {
        public Dictionary<string, List<string>>? Permissions { get; set; }
    }

    private sealed class RetiredYaml
    {
        public List<string>? Teams { get; set; }
    }

    private sealed class TeamYaml
    {
        public string? Id { get; set; }
        public string? Prefix { get; set; }
        public List<string>? Owners { get; set; }
        public List<string>? Clients { get; set; }
        public List<string>? Deployers { get; set; }
        public Dictionary<string, List<string>>? Exports { get; set; }
        public List<string>? Uses { get; set; }
    }
}
