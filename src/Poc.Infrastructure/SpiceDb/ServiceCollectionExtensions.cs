using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;

namespace Poc.Infrastructure.SpiceDb;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the SpiceDB-backed <see cref="IAuthorizer"/>, <see cref="IRelationshipStore"/>, <see cref="ISchemaStore"/> and <see cref="ISchemaWriter"/>.</summary>
    public static IServiceCollection AddSpiceDbAuthorization(this IServiceCollection services, SpiceDbOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(new SpiceDbConnection(options));
        services.AddSingleton<IAuthorizer, SpiceDbAuthorizer>();
        services.AddSingleton<IAuthorizerAtRevision, SpiceDbAuthorizer>();
        services.AddSingleton<IRelationshipStore, SpiceDbRelationshipStore>();
        services.AddSingleton<ISchemaStore, SpiceDbSchemaStore>();
        services.AddSingleton<ISchemaWriter, SpiceDbSchemaStore>();
        return services;
    }
}
