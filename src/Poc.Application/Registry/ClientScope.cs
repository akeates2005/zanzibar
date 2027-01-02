using System.Collections.Concurrent;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;

namespace Poc.Application.Registry;

/// <summary>The program may not do this to this type. Maps to 403.</summary>
public sealed class OutOfScopeException(string client, string what) : Exception($"'{client}' may not {what}.");

/// <summary>
/// What a program may do, by the ownership registry. Teams hold no engine key, so this is what stands between one team's
/// program and another team's data.
/// </summary>
public sealed class ClientScope(IAuthorizer authorizer, IRelationshipReader tuples, TimeProvider time)
{
    /// <summary>
    /// How long a program keeps a read permission after losing it (Andrew, 2027-01-01). Only permissions are remembered, never
    /// refusals: a refusal can name anything, so remembering those would let a caller fill the memory.
    /// </summary>
    public static readonly TimeSpan ReadLifetime = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<(string Client, ResourceRef Object, string Permission), long> _allowed = new();

    /// <summary>The program's own types, the shared types, or a permission that the owner exports and the program's team uses.</summary>
    public async Task RequireReadAsync(string client, string type, string permission, CancellationToken ct)
    {
        if (SchemaNames.PrefixOf(type) != SchemaNames.PlatformPrefix
            && (await RememberedAsync(client, RegistryNames.NamespaceOf(type), RegistryNames.Read, ct).ConfigureAwait(false)
                || await RememberedAsync(client, RegistryNames.ExportOf(type, permission), RegistryNames.Read, ct).ConfigureAwait(false)))
            return;
        throw new OutOfScopeException(client, $"read '{permission}' on {type}");
    }

    /// <summary>The program's own types or the shared types, as the subject of a question.</summary>
    public async Task RequireSubjectAsync(string client, string type, CancellationToken ct)
    {
        if (SchemaNames.PrefixOf(type) != SchemaNames.PlatformPrefix
            && await RememberedAsync(client, RegistryNames.NamespaceOf(type), RegistryNames.Read, ct).ConfigureAwait(false))
            return;
        throw new OutOfScopeException(client, $"ask about {type}");
    }

    /// <summary>The program's own types only: tuples show more than permissions do, and nobody offers them.</summary>
    public async Task RequireTupleReadAsync(string client, string type, CancellationToken ct)
    {
        if (await RememberedAsync(client, RegistryNames.NamespaceOf(type), RegistryNames.Write, ct).ConfigureAwait(false)) return;
        throw new OutOfScopeException(client, $"read the tuples of {type}");
    }

    /// <summary>
    /// The program's own types only, asked of the engine every time. The result must go with the write: then a program that is
    /// cut off between this answer and the write is still refused.
    /// </summary>
    public async Task<IReadOnlyList<RelationshipPrecondition>> RequireWriteAsync(string client, string type, CancellationToken ct)
    {
        var owned = RegistryNames.NamespaceOf(type);
        if (await authorizer.CheckAsync(Subject(client), RegistryNames.Write, owned, ct).ConfigureAwait(false))
        {
            var owners = await tuples.ReadAsync(new RelationshipFilter(owned.Type, owned.Id, RegistryNames.OwnerRelation), ct).ConfigureAwait(false);
            if (owners is [var owner])
            {
                return
                [
                    RelationshipPrecondition.Holds(owner),
                    RelationshipPrecondition.Holds(new(new(owner.Subject.Type, owner.Subject.Id), RegistryNames.ClientRelation, Subject(client))),
                ];
            }
        }

        throw new OutOfScopeException(client, $"write {type}");
    }

    private static SubjectRef Subject(string client) => new(RegistryNames.Client, client);

    private async Task<bool> RememberedAsync(string client, ResourceRef resource, string permission, CancellationToken ct)
    {
        // The id is made from a type that the caller named, and the registry holds nothing that the engine cannot store.
        if (!EngineObjectId.IsValid(resource.Id)) return false;
        var key = (client, resource, permission);
        if (_allowed.TryGetValue(key, out var at) && time.GetElapsedTime(at) < ReadLifetime) return true;

        // Counted from before the question, so that the answer is never older than the lifetime.
        at = time.GetTimestamp();
        var allowed = await authorizer.CheckAsync(Subject(client), permission, resource, ct).ConfigureAwait(false);
        if (allowed) _allowed[key] = at;
        else _allowed.TryRemove(key, out _);
        return allowed;
    }
}
