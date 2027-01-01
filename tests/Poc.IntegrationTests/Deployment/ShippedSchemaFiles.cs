namespace Poc.IntegrationTests.Deployment;

/// <summary>The compiled schema and every team's validation file, laid out as in the repository's <c>authz</c> folder.</summary>
internal static class ShippedSchemaFiles
{
    public const string Matrix = "core/validation.yaml";
    public const string CommerceRules = "teams/commerce/validation.yaml";

    private static string Source => Path.Combine(AppContext.BaseDirectory, "authz");

    public static void CopyAllTo(string folder)
    {
        var names = Directory.GetFiles(Source, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Source, f).Replace('\\', '/')).ToList();
        Assert.Contains("schema.zed", names);
        Assert.Contains(Matrix, names);
        Assert.Contains(CommerceRules, names);
        foreach (var name in names) CopyTo(folder, name);
    }

    public static void CopyTo(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(Source, name), target, overwrite: true);
    }
}
