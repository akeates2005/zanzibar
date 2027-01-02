using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;

namespace Poc.AuthzClient;

public static class AuthzClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IAuthorizer"/>, <see cref="IAuthorizerAtRevision"/>, <see cref="IRelationshipStore"/> and
    /// <see cref="IRelationshipReader"/> as clients of the platform service, so that a program asks and writes the same way as one
    /// that holds the engine. They share one connection and one sign-in.
    /// </summary>
    /// <exception cref="InvalidOperationException">A setting is missing, or an address is not https.</exception>
    public static IServiceCollection AddAuthzClient(this IServiceCollection services, AuthzClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        services.AddSingleton(sp => new ServiceConnection(options, sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton(sp => new ServiceAuthorizer(sp.GetRequiredService<ServiceConnection>()));
        services.AddSingleton<IAuthorizer>(sp => sp.GetRequiredService<ServiceAuthorizer>());
        services.AddSingleton<IAuthorizerAtRevision>(sp => sp.GetRequiredService<ServiceAuthorizer>());
        services.AddSingleton<IRelationshipStore, ServiceRelationshipStore>();
        services.AddSingleton<IRelationshipReader>(sp => sp.GetRequiredService<IRelationshipStore>());
        return services;
    }
}
