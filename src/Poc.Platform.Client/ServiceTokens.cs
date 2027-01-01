using System.Net.Http.Json;
using System.Text.Json;

namespace Poc.Platform.Client;

/// <summary>Where the service's own token comes from.</summary>
public interface IServiceTokenSource
{
    Task<string> GetTokenAsync(CancellationToken ct);

    /// <summary>Forget any cached token, because the platform did not accept it.</summary>
    void Invalidate();
}

/// <summary>
/// Tokens from the stub issuer, for development only: it asks for no secret. A real identity provider needs its own
/// implementation.
/// </summary>
public sealed class StubIssuerTokenSource(HttpClient issuer, string clientId, TimeProvider time) : IServiceTokenSource, IDisposable
{
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IssuedToken? _current;

    public void Dispose() => _gate.Dispose();

    public void Invalidate() => Volatile.Write(ref _current, null);

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _current) is { } held && held.ExpiresAt - RenewBefore > time.GetUtcNow()) return held.AccessToken;

            using var response = await issuer.PostAsJsonAsync("dev/service-token", new { clientId }, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var issued = await response.Content.ReadFromJsonAsync<IssuedToken>(ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(issued?.AccessToken)) throw new PlatformUnavailableException("The token issuer returned no token.");
            Volatile.Write(ref _current, issued);
            return issued.AccessToken;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PlatformUnavailableException("No service token could be obtained.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record IssuedToken(string AccessToken, DateTimeOffset ExpiresAt);
}
