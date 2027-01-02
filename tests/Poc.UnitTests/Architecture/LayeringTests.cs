using System.Reflection;
using System.Xml.Linq;
using NetArchTest.Rules;
using Poc.AccessManagement;
using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Persistence;
using Poc.AuthzClient;
using Poc.Infrastructure.SpiceDb;
using Poc.Shipping;

namespace Poc.UnitTests.Architecture;

/// <summary>
/// Layering rules from the PRD: Poc.Domain references nothing; Poc.Application references only Poc.Domain;
/// Authzed.Net is referenced by Poc.Infrastructure alone.
/// </summary>
public sealed class LayeringTests
{
    private static readonly Assembly Domain = Assembly.Load("Poc.Domain");
    private static readonly Assembly Application = typeof(IAuthorizer).Assembly;
    private static readonly Assembly AccessManagement = typeof(AccessManagementServiceCollectionExtensions).Assembly;
    private static readonly Assembly Infrastructure = typeof(SpiceDbConnection).Assembly;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Poc.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Poc.sln not found above the test output directory.");
    }

    /// <summary>Project and package references declared in each src project file.</summary>
    private static Dictionary<string, (string[] Projects, string[] Packages)> SourceProjects()
    {
        var result = new Dictionary<string, (string[], string[])>();
        foreach (var file in Directory.GetFiles(Path.Combine(RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var xml = XDocument.Load(file);
            var projects = xml.Descendants("ProjectReference")
                .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', '/'))).ToArray();
            var packages = xml.Descendants("PackageReference").Select(e => (string)e.Attribute("Include")!).ToArray();
            result[Path.GetFileNameWithoutExtension(file)] = (projects, packages);
        }

        return result;
    }

    [Fact]
    public void Domain_project_references_nothing()
    {
        var (projects, packages) = SourceProjects()["Poc.Domain"];
        Assert.Empty(projects);
        Assert.Empty(packages);
    }

    [Fact]
    public void Application_project_references_only_Domain()
    {
        var (projects, packages) = SourceProjects()["Poc.Application"];
        Assert.Equal(["Poc.Domain"], projects);
        Assert.Empty(packages);
    }

    [Fact]
    public void Only_Infrastructure_references_Authzed_Net()
    {
        var offenders = SourceProjects().Where(p => p.Value.Packages.Contains("Authzed.Net")).Select(p => p.Key).ToList();
        Assert.Equal(["Poc.Infrastructure"], offenders);
    }

    [Fact]
    public void No_source_project_other_than_Infrastructure_uses_grpc_or_authzed_types()
    {
        foreach (var assembly in new[] { Domain, Application, AccessManagement })
        {
            var result = Types.InAssembly(assembly).ShouldNot()
                .HaveDependencyOnAny("Authzed", "Grpc", "Google.Protobuf", "Poc.Infrastructure").GetResult();
            Assert.True(result.IsSuccessful, $"{assembly.GetName().Name}: {string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void Domain_types_depend_on_no_other_project()
    {
        var result = Types.InAssembly(Domain).ShouldNot().HaveDependencyOnAny("Poc.Application", "Poc.Infrastructure").GetResult();
        Assert.True(result.IsSuccessful);
        Assert.DoesNotContain(Domain.GetReferencedAssemblies(), a => a.Name!.StartsWith("Poc.", StringComparison.Ordinal));
    }

    [Fact]
    public void Application_assembly_references_no_Infrastructure()
    {
        Assert.DoesNotContain(Application.GetReferencedAssemblies(), a => a.Name == "Poc.Infrastructure");
    }

    [Fact]
    public void Infrastructure_adapter_does_reference_the_engine_client_so_the_rules_above_are_meaningful()
    {
        Assert.Contains(Infrastructure.GetReferencedAssemblies(), a => a.Name == "Authzed.Net");
    }

    /// <summary>
    /// PRD rule 6: Commerce code never writes tuples. Only these types may touch the relationship store: the projector
    /// and Access Management (the two writers), reconciliation repair and the start-up reset (both named in the PRD), and
    /// the adapter that implements it; the registry sync, which writes only the registry's own types; and the platform
    /// service's writes for other teams' programs, which this application does not register. Anything new must be added here deliberately.
    /// </summary>
    [Fact]
    public void Only_the_named_components_may_depend_on_the_relationship_store()
    {
        var allowed = new[]
        {
            "Poc.Infrastructure.SpiceDb.SpiceDbRelationshipStore",
            "Poc.Infrastructure.Projection.OutboxProjector",
            "Poc.AccessManagement.AccessService",
            "Poc.Application.Reconciliation.ReconciliationService",
            "Poc.Infrastructure.Startup.StartupSequence",
            "Poc.Infrastructure.Deployment.RegistrySync",
            "Poc.Application.Registry.TeamWrites",
            // Composition root: these only register the interface in the container; they never call it.
            "Poc.Infrastructure.SpiceDb.ServiceCollectionExtensions",
            "Poc.Infrastructure.InfrastructureServiceCollectionExtensions",
        };
        string[] stores = [typeof(IRelationshipStore).FullName!, typeof(IConditionalRelationshipStore).FullName!];

        foreach (var assembly in new[] { Domain, Application, AccessManagement, Infrastructure })
        {
            var dependents = Types.InAssembly(assembly).That().HaveDependencyOnAny(stores).GetTypes()
                .Select(t => t.FullName!)
                .Where(n => !n.Contains('+') && !n.Contains('<')) // skip compiler-generated nested types
                .Where(n => !stores.Contains(n))
                .Order().ToList();
            Assert.Empty(dependents.Except(allowed));
        }
    }

    /// <summary>
    /// Preserve mode exists so that real data is never wiped. Start-up and the assessment there may not hold anything that
    /// can write or delete a tuple, seed, or run the wiping sequence.
    /// </summary>
    [Fact]
    public void Preserve_startup_cannot_wipe_or_seed()
    {
        var preserving = Types.InAssembly(Infrastructure).That().HaveName("PreserveStartup").Or().HaveName("StoreAssessment");
        Assert.Equal(["PreserveStartup", "StoreAssessment"], preserving.GetTypes().Select(t => t.Name).Order());

        var result = Types.InAssembly(Infrastructure).That().HaveName("PreserveStartup").Or().HaveName("StoreAssessment")
            .ShouldNot().HaveDependencyOnAny(
                typeof(IRelationshipStore).FullName!, "Poc.Infrastructure.Seeding.Seeder", "Poc.Infrastructure.Startup.StartupSequence").GetResult();
        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }

    /// <summary>A schema write replaces the whole schema, other teams' types included, so only these may hold the writer.</summary>
    [Fact]
    public void Only_demo_startup_and_the_deploy_command_may_write_the_schema()
    {
        var writer = typeof(ISchemaWriter).FullName!;
        var dependents = new[] { Domain, Application, AccessManagement, Infrastructure }
            .SelectMany(a => Types.InAssembly(a).That().HaveDependencyOn(writer).GetTypes())
            .Select(t => t.FullName!)
            .Where(n => !n.Contains('+') && !n.Contains('<') && n != writer)
            .Order().ToList();
        Assert.Equal(
            [
                "Poc.Infrastructure.Deployment.SchemaDeployer",
                "Poc.Infrastructure.SpiceDb.ServiceCollectionExtensions", // only registers it
                "Poc.Infrastructure.SpiceDb.SpiceDbSchemaStore",
                "Poc.Infrastructure.Startup.StartupSequence",
            ],
            dependents);
    }

    [Fact]
    public void The_read_side_of_access_management_can_only_read_tuples()
    {
        // AccessQueryService lists grants and group membership. It takes IRelationshipReader, so it cannot write one.
        var result = Types.InAssembly(AccessManagement).That().HaveName("AccessQueryService")
            .ShouldNot().HaveDependencyOn(typeof(IRelationshipStore).FullName!).GetResult();
        Assert.True(result.IsSuccessful);
        Assert.Single(Types.InAssembly(AccessManagement).That().HaveName("AccessQueryService").GetTypes());
    }

    /// <summary>
    /// Access Management is entered through <see cref="IAccessCommands"/> and <see cref="IAccessQueries"/> only, so moving it
    /// to a program of its own means another implementation of those two and nothing else.
    /// </summary>
    [Fact]
    public void Access_management_shows_the_rest_of_the_application_nothing_but_its_registration()
    {
        Assert.Equal([typeof(AccessManagementServiceCollectionExtensions)], AccessManagement.GetExportedTypes());

        var projects = SourceProjects();
        Assert.Equal(["Poc.Application"], projects["Poc.AccessManagement"].Projects);
        Assert.Equal(["Poc.Api"], projects.Where(p => p.Value.Projects.Contains("Poc.AccessManagement")).Select(p => p.Key));
    }

    /// <summary>
    /// The client library is what other teams' programs reference. It uses the ports and nothing else of this application, so it
    /// can become a package of its own once the ports do (zanzibar-2fv), and it has no way to the engine.
    /// </summary>
    [Fact]
    public void The_client_library_uses_the_ports_and_nothing_else_of_this_application()
    {
        var client = typeof(AuthzClientOptions).Assembly;
        Assert.Equal(["Poc.Application"], SourceProjects()["Poc.AuthzClient"].Projects);
        Assert.Equal(["Microsoft.Extensions.DependencyInjection.Abstractions"], SourceProjects()["Poc.AuthzClient"].Packages);

        var others = Application.GetTypes().Select(t => t.Namespace).Where(n => n is not (null or "Poc.Application.Authorization")).Distinct().ToArray();
        Assert.Contains("Poc.Application.Commerce", others);
        var result = Types.InAssembly(client).ShouldNot().HaveDependencyOnAny([.. others!, "Poc.Domain"]).GetResult();
        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }

    /// <summary>
    /// A second team's service sees the platform only through the client library and the ports behind it. If shipping needs more
    /// platform code than that, it is a finding to record, not a reference to add.
    /// </summary>
    [Fact]
    public void Shipping_uses_the_client_library_and_the_ports_and_nothing_else_of_the_platform()
    {
        var projects = SourceProjects();
        Assert.Equal(["Poc.AuthzClient"], projects["Poc.Shipping"].Projects);
        Assert.DoesNotContain(projects, p => p.Value.Projects.Contains("Poc.Shipping"));

        // The client library brings Poc.Application with it, so the project file alone does not show what is used.
        var others = Application.GetTypes().Select(t => t.Namespace).Where(n => n is not (null or "Poc.Application.Authorization")).Distinct().ToArray();
        var result = Types.InAssembly(typeof(ShippingApp).Assembly).ShouldNot().HaveDependencyOnAny([.. others!, "Poc.Domain"]).GetResult();
        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }

    /// <summary>
    /// Only Access Management reads or writes the grant audit and applies the directory rules. The exceptions are the
    /// adapters that implement the two stores and the composition root that registers them.
    /// </summary>
    [Fact]
    public void Only_access_management_uses_the_grant_audit_and_the_group_directory()
    {
        string[] stores = [typeof(IGrantAuditStore).FullName!, typeof(IDirectoryStore).FullName!];
        var dependents = new[] { Domain, Application, AccessManagement, Infrastructure }
            .SelectMany(a => Types.InAssembly(a).That().HaveDependencyOnAny(stores).GetTypes())
            .Select(t => t.FullName!)
            .Where(n => !n.Contains('+') && !n.Contains('<') && !stores.Contains(n))
            .Order().ToList();
        Assert.Equal(
            [
                "Poc.AccessManagement.AccessQueryService",
                "Poc.AccessManagement.AccessService",
                "Poc.Infrastructure.InfrastructureServiceCollectionExtensions",
                "Poc.Infrastructure.Persistence.EfDirectoryStore",
                "Poc.Infrastructure.Persistence.EfGrantAuditStore",
            ],
            dependents);
    }

    [Fact]
    public void Commerce_types_have_no_dependency_on_the_relationship_store_or_the_engine_client()
    {
        var result = Types.InAssembly(Domain).That().ResideInNamespace("Poc.Domain.Commerce")
            .ShouldNot().HaveDependencyOnAny(typeof(IRelationshipStore).FullName!, "Authzed", "Grpc").GetResult();
        Assert.True(result.IsSuccessful);
    }

    [Fact]
    public void The_dependency_rule_would_detect_a_violation()
    {
        // Proves the NetArchTest rule can fail: Infrastructure legitimately depends on Authzed, so the same rule fails there.
        var result = Types.InAssembly(Infrastructure).ShouldNot().HaveDependencyOnAny("Authzed").GetResult();
        Assert.False(result.IsSuccessful);
    }
}
