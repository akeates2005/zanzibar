using Microsoft.EntityFrameworkCore;
using Poc.Application.Persistence;
using Poc.Domain.Common;
using Poc.Domain.Platform;

namespace Poc.Infrastructure.Persistence;

public sealed class EfObjectOutbox(IDbContextFactory<PocDbContext> factory, TimeProvider time) : IObjectOutbox
{
    public async Task<long> EnqueueAsync(IDomainEvent change, CancellationToken ct)
    {
        var (type, payload) = OutboxEventSerializer.Serialize(change);
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var message = new OutboxMessage { Type = type, Payload = payload, CreatedAt = time.GetUtcNow() };
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return message.Sequence;
    }

    public async Task<bool> IsPendingAsync(long sequence, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.OutboxMessages.AnyAsync(m => m.Sequence == sequence && m.ProcessedAt == null, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ObjectRegistered>> PendingRegistrationsAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var waiting = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.ProcessedAt == null && m.Type == nameof(ObjectRegistered))
            .ToListAsync(ct).ConfigureAwait(false);
        return waiting.Select(m => (ObjectRegistered)OutboxEventSerializer.Deserialize(m.Type, m.Payload)).ToList();
    }
}
