using Poc.Application.Authorization;
using Poc.Infrastructure.SpiceDb;

namespace Poc.IntegrationTests.Fixtures;

/// <summary>Wraps the real schema store so a test can act between the deploy command's steps, or lose an answer.</summary>
public sealed class FaultInjectingSchemaStore(SpiceDbSchemaStore inner) : ISchemaStore, ISchemaWriter
{
    private int _reads;
    private bool _down;

    /// <summary>Runs before each read of the schema text, with the number of that read (1 is the first).</summary>
    public Func<int, Task>? BeforeRead { get; set; }

    /// <summary>Runs after the engine has applied a write, before the caller hears of it.</summary>
    public Func<Task>? AfterWrite { get; set; }

    /// <summary>The write never reaches the engine and the caller is told there was no answer.</summary>
    public bool DropWrite { get; set; }

    /// <summary>The engine applies the write, but the caller is told there was no answer.</summary>
    public bool LoseAnswerToWrite { get; set; }

    /// <summary>The engine cannot be reached once the write has been sent.</summary>
    public bool DownAfterWrite { get; set; }

    public int Writes { get; private set; }

    public async Task WriteAsync(string schemaText, CancellationToken ct)
    {
        Writes++;
        _down = DownAfterWrite;
        if (DropWrite) throw NoAnswer("WriteSchema");
        await inner.WriteAsync(schemaText, ct);
        if (AfterWrite is not null) await AfterWrite();
        if (LoseAnswerToWrite) throw NoAnswer("WriteSchema");
    }

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        if (BeforeRead is not null) await BeforeRead(++_reads);
        return await inner.ReadAsync(ct);
    }

    public Task<IReadOnlyList<ReflectedDefinition>> ReflectAsync(CancellationToken ct) => inner.ReflectAsync(ct);

    public Task<IReadOnlyList<SchemaDifference>> CompareAsync(string schemaText, CancellationToken ct) =>
        _down ? throw NoAnswer("DiffSchema") : inner.CompareAsync(schemaText, ct);

    public Task<IReadOnlyList<SchemaMember>> DependentsAsync(SchemaMember member, CancellationToken ct) => inner.DependentsAsync(member, ct);

    private static AuthorizationUnavailableException NoAnswer(string operation) =>
        new(operation, "DeadlineExceeded: injected", new TimeoutException(), isTransient: true);
}
