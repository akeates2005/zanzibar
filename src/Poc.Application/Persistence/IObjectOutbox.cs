using Poc.Domain.Platform;

namespace Poc.Application.Persistence;

/// <summary>Outbox messages for other teams' objects, which no aggregate of this application raises.</summary>
public interface IObjectOutbox
{
    /// <summary>Saves the message and returns its sequence number. Flushing is the caller's next step.</summary>
    Task<long> EnqueueAsync(Poc.Domain.Common.IDomainEvent change, CancellationToken ct);

    /// <summary>Whether the message is still waiting to be applied.</summary>
    Task<bool> IsPendingAsync(long sequence, CancellationToken ct);

    /// <summary>Registrations not yet applied, failed ones included.</summary>
    Task<IReadOnlyList<ObjectRegistered>> PendingRegistrationsAsync(CancellationToken ct);
}
