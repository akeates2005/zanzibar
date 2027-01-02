using Microsoft.EntityFrameworkCore;
using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Application.Common;
using Poc.Application.Persistence;
using Poc.Domain.Common;
using Poc.Domain.Directory;
using Poc.Infrastructure.Persistence;

namespace Poc.Infrastructure.Startup;

/// <summary>The system is not in a state that bootstrap may change. Nothing was written.</summary>
public sealed class BootstrapRefusedException(string message) : Exception(message);

/// <summary>
/// Gives an empty system its first platform administrator: one user row, and one grant through the real command with the
/// system actor, so it is audited. It refuses a system that holds data, with one exception: its own interrupted run, which
/// left the user in the database and nothing in SpiceDB. Without that exception a crash would leave a system that neither
/// serves nor bootstraps.
/// </summary>
public sealed class AdminBootstrap(
    PocDatabase database,
    IDbContextFactory<PocDbContext> factory,
    StoreAssessment assessment,
    AccessModelSource accessModel,
    IRepository<User> users,
    IUnitOfWork unitOfWork,
    IAccessCommands access)
{
    /// <returns><c>true</c> when this finished an interrupted run, keeping the details that run stored.</returns>
    public async Task<bool> RunAsync(string id, string displayName, string email, CancellationToken ct)
    {
        // Validates every field before either store is touched. The system id is not a person (Actor.ForUser says why).
        var user = User.Create(id, displayName, email);
        if (user.Id == Actor.SystemUserId) throw new DomainRuleException($"'{Actor.SystemUserId}' is reserved and cannot be a user id.");

        await database.EnsureCreatedAsync(factory, ct).ConfigureAwait(false);
        var finding = await assessment.RunAsync(ct).ConfigureAwait(false);
        var resuming = finding.State == StoreState.EngineEmpty && await HoldsOnlyAsync(user.Id, ct).ConfigureAwait(false);
        if (finding.State != StoreState.NotBootstrapped && !resuming) throw new BootstrapRefusedException(RefusalFor(finding));

        if (!resuming)
        {
            users.Add(user);
            await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        await accessModel.LoadAsync(ct).ConfigureAwait(false);
        await access.GrantAsync(
            Actor.System, new GrantTarget(PlatformSchema.Main, PlatformSchema.Relations.Administrator, SubjectRef.User(user.Id)), ct).ConfigureAwait(false);
        return resuming;
    }

    private static string RefusalFor(StoreFinding finding) => finding.State switch
    {
        StoreState.Serve => "The system already holds data, so it does not need bootstrapping.",
        StoreState.EngineEmpty => "The database already holds data other than an interrupted bootstrap of this user.",
        StoreState.DatabaseEmpty => "SpiceDB already holds data.",
        _ => finding.Reason ?? finding.State.ToString(),
    };

    /// <summary>Whether the database holds this user, audit rows for their platform administrator role, and nothing else.</summary>
    private async Task<bool> HoldsOnlyAsync(string userId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Users.AnyAsync(u => u.Id == userId, ct).ConfigureAwait(false)
            && !await db.Users.AnyAsync(u => u.Id != userId, ct).ConfigureAwait(false)
            && !await db.GrantAudit.AnyAsync(a => a.ResourceType != PlatformSchema.Type || a.ResourceId != PlatformSchema.MainId
                || a.Relation != PlatformSchema.Relations.Administrator || a.SubjectType != UserSchema.Type || a.SubjectId != userId, ct).ConfigureAwait(false)
            && !await db.Customers.AnyAsync(ct).ConfigureAwait(false)
            && !await db.Domains.AnyAsync(ct).ConfigureAwait(false)
            && !await db.Wallets.AnyAsync(ct).ConfigureAwait(false)
            && !await db.Subscriptions.AnyAsync(ct).ConfigureAwait(false)
            && !await db.Groups.AnyAsync(ct).ConfigureAwait(false)
            && !await db.OutboxMessages.AnyAsync(ct).ConfigureAwait(false);
    }
}
