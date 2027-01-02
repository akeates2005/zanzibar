using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;

namespace Poc.Infrastructure.SpiceDb;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the ports that SpiceDB stands behind: questions, tuples and the schema.</summary>
    public static IServiceCollection AddSpiceDbAuthorization(this IServiceCollection services, SpiceDbOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(new SpiceDbConnection(options));
        services.AddSingleton<IAuthorizer, SpiceDbAuthorizer>();
        services.AddSingleton<IAuthorizerAtRevision, SpiceDbAuthorizer>();
        services.AddSingleton<ICheckExplainer, SpiceDbAuthorizer>();
        services.AddSingleton<IConditionalRelationshipStore, SpiceDbRelationshipStore>();
        services.AddSingleton<IRelationshipStore>(sp => sp.GetRequiredService<IConditionalRelationshipStore>());
        services.AddSingleton<ISchemaStore, SpiceDbSchemaStore>();
        services.AddSingleton<ISchemaWriter, SpiceDbSchemaStore>();
        return services;
    }
}
