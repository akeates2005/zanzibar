using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Poc.Platform.Client;

/// <summary>Whether a registration or removal has reached the engine, or the platform has accepted it and will apply it.</summary>
public enum PlatformChange
{
    Applied,
    Pending,
}

/// <summary>
/// A team's service calling the platform. Every method either returns what the platform said or throws; there is no path
/// that reads a failure as permission. The timeout is the <see cref="HttpClient"/>'s.
/// </summary>
public sealed class PlatformClient(HttpClient http, IServiceTokenSource tokens)
{
    /// <summary>An answer for every permission asked about, or an exception.</summary>
    public async Task<IReadOnlyDictionary<string, bool>> CheckAsync(
        string userId, string resourceType, string resourceId, IReadOnlyCollection<string> permissions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var (_, body) = await SendAsync<CheckBody>(
            HttpMethod.Post, "platform/v1/check", new { userId, resourceType, resourceId, permissions }, ct).ConfigureAwait(false);
        if (body?.Permissions is not { } held || permissions.Any(p => !held.ContainsKey(p)))
            throw new PlatformUnavailableException("The platform's answer did not cover every permission asked about.");
        return held;
    }

    public async Task<IReadOnlyList<string>> LookupAsync(string userId, string resourceType, string permission, CancellationToken ct)
    {
        var (_, body) = await SendAsync<LookupBody>(
            HttpMethod.Post, "platform/v1/lookup", new { userId, resourceType, permission }, ct).ConfigureAwait(false);
        return body?.Ids ?? throw new PlatformUnavailableException("The platform's answer held no list.");
    }

    public async Task<PlatformChange> RegisterAsync(string type, string id, string parentType, string parentId, CancellationToken ct)
    {
        var (status, _) = await SendAsync<JsonElement?>(
            HttpMethod.Put, "platform/v1/objects", new { type, id, parentType, parentId }, ct).ConfigureAwait(false);
        return Change(status);
    }

    public async Task<PlatformChange> RemoveAsync(string type, string id, CancellationToken ct)
    {
        var path = $"platform/v1/objects?type={Uri.EscapeDataString(type)}&id={Uri.EscapeDataString(id)}";
        var (status, _) = await SendAsync<JsonElement?>(HttpMethod.Delete, path, null, ct).ConfigureAwait(false);
        return Change(status);
    }

    private static PlatformChange Change(HttpStatusCode status) =>
        status == HttpStatusCode.Accepted ? PlatformChange.Pending : PlatformChange.Applied;

    private async Task<(HttpStatusCode Status, T? Body)> SendAsync<T>(HttpMethod method, string path, object? content, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (content is not null) request.Content = JsonContent.Create(content);

        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            var status = response.StatusCode;
            if (status is HttpStatusCode.OK)
                return (status, await response.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false));
            if (status is HttpStatusCode.NoContent or HttpStatusCode.Accepted) return (status, default);

            if (status == HttpStatusCode.Unauthorized) tokens.Invalidate();
            // Only a client error that says something about the request itself is final. Anything else, including a
            // redirect or a status not expected here, is no answer.
            if ((int)status is < 400 or >= 500
                || status is HttpStatusCode.Unauthorized or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
                throw new PlatformUnavailableException($"The platform answered {(int)status}.");

            var problem = await response.Content.ReadFromJsonAsync<ProblemBody>(ct).ConfigureAwait(false);
            throw new PlatformRefusedException(status, problem?.Code, $"The platform refused the request with {(int)status}: {problem?.Detail}");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PlatformUnavailableException("The platform could not be reached or did not answer in time.", ex);
        }
    }

    private sealed record CheckBody(Dictionary<string, bool>? Permissions);

    private sealed record LookupBody(List<string>? Ids);

    private sealed record ProblemBody(string? Detail, string? Code);
}
