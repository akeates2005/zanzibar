using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Access;

namespace Poc.AccessManagement;

public static class AccessManagementServiceCollectionExtensions
{
    /// <summary>
    /// Registers Access Management behind <see cref="IAccessCommands"/> and <see cref="IAccessQueries"/>. Its stores (the grant
    /// audit, users and groups) and the engine come from the host, as the ports in <c>Poc.Application</c>.
    /// </summary>
    public static IServiceCollection AddAccessManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IAccessCommands, AccessService>();
        services.AddScoped<IAccessQueries, AccessQueryService>();
        return services;
    }
}
