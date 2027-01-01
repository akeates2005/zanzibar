using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Commerce;
using Poc.Application.Persistence;
using Poc.Application.Projection;
using Poc.Application.Queries;
using Poc.Application.Reconciliation;
using Poc.Infrastructure.Persistence;
using Poc.Infrastructure.Projection;
using Poc.Infrastructure.Seeding;
using Poc.Infrastructure.SpiceDb;
using Poc.Infrastructure.Startup;

namespace Poc.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers persistence, the outbox projector, access management, reconciliation, seeding, start-up and the two
    /// background workers. Call <see cref="IStoreStartup.RunAsync"/> once the host is up, until it returns <c>true</c>.
    /// </summary>
    public static IServiceCollection AddPocInfrastructure(this IServiceCollection services, PocOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddSpiceDbAuthorization(options.SpiceDb);

        services.AddSingleton<PocDatabase>();
        services.AddDbContextFactory<PocDbContext>((sp, builder) => builder.UseSqlite(sp.GetRequiredService<PocDatabase>().ConnectionString));
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<PocDbContext>>().CreateDbContext());
        services.AddScoped(typeof(IRepository<>), typeof(EfRepository<>));
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IDirectoryStore, EfDirectoryStore>();
        services.AddSingleton<IGrantAuditStore, EfGrantAuditStore>();
        services.AddSingleton<IAuthzTokenStore, EfAuthzTokenStore>();
        services.AddSingleton<IStructuralReferenceSource, EfReconciliationSource>();
        services.AddSingleton<IAccessLog, AccessLog>();
        services.AddSingleton<IRelationshipReader>(sp => sp.GetRequiredService<IRelationshipStore>()); // same instance, read-only view

        services.AddSingleton<OutboxProjector>();
        services.AddSingleton<IAuthorizationProjector>(sp => sp.GetRequiredService<OutboxProjector>());
        services.AddSingleton<IOutboxInspector>(sp => sp.GetRequiredService<OutboxProjector>());
        services.AddSingleton<ICommerceQueries, EfCommerceQueries>();
        services.AddSingleton<IDirectoryQueries, EfDirectoryQueries>();
        services.AddScoped<CommerceService>();
        services.AddScoped<ObjectReadService>();
        services.AddSingleton<AccessModelSource>();
        services.AddSingleton<ObjectHierarchy>();
        services.AddScoped<AccessQueryService>();
        services.AddScoped<AccessService>();
        services.AddScoped<DefaultGrantPolicy>();
        services.AddSingleton<Poc.Application.Platform.TeamAccessService>();
        services.AddSingleton<IObjectOutbox, EfObjectOutbox>();
        services.AddSingleton<Poc.Application.Platform.ChildObjects>();
        services.AddSingleton<Poc.Application.Platform.TeamObjectService>();

        services.AddSingleton<ReconciliationService>();
        services.AddSingleton<ReconciliationRunner>();
        services.AddSingleton<RuntimeState>();
        services.AddSingleton<StoreAssessment>();
        services.AddSingleton<SchemaRecovery>();
        if (options.StartupMode == StartupMode.Preserve)
        {
            // Nothing that wipes or seeds is registered, so nothing can reach it.
            services.AddSingleton<IStoreStartup, PreserveStartup>();
            services.AddScoped<AdminBootstrap>();
        }
        else
        {
            services.AddScoped<Seeder>();
            services.AddSingleton<StartupSequence>();
            services.AddSingleton<IStoreStartup>(sp => sp.GetRequiredService<StartupSequence>());
        }

        services.AddHostedService<OutboxFlushWorker>();
        services.AddHostedService<ReconciliationWorker>();
        services.AddHostedService<EngineWatchdog>();
        return services;
    }
}
