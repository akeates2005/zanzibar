using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Poc.Application.Authorization;

namespace Poc.AuthzClient;

/// <summary>
/// One program's connection to the platform service: it signs in, keeps the token until shortly before it ends, and turns every
/// failure into an exception. Nothing that goes wrong is ever an answer, so a caller that catches nothing denies.
/// </summary>
internal sealed class ServiceConnection : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly AuthzClientOptions _options;
    private readonly TimeProvider _time;
    private readonly HttpClient _http;
    private readonly Uri _root;
    private readonly SemaphoreSlim _signingIn = new(1, 1);
    private Token? _token;

    public ServiceConnection(AuthzClientOptions options, TimeProvider time)
        : this(options, time, new SocketsHttpHandler
        {
            // A redirect would carry the token or the secret somewhere else.
            AllowAutoRedirect = false,
            // So that a copy of the service that has moved or gone is noticed.
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        })
    {
    }

    internal ServiceConnection(AuthzClientOptions options, TimeProvider time, HttpMessageHandler handler)
    {
        options.Validate();
        _options = options;
        _time = time;
        _root = new Uri(options.ServiceUrl!.AbsoluteUri.TrimEnd('/') + "/v1/");
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // the deadline below covers signing in too
    }

    public async Task<TAnswer> AskAsync<TAnswer>(string path, object question, CancellationToken ct)
        where TAnswer : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_options.Deadline);
        try
        {
            var token = await TokenAsync(refused: null, deadline.Token).ConfigureAwait(false);
            var response = await SendAsync(path, question, token, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // The issuer may have changed its key since this token was made. A new token is tried once.
                response.Dispose();
                token = await TokenAsync(refused: token, deadline.Token).ConfigureAwait(false);
                response = await SendAsync(path, question, token, deadline.Token).ConfigureAwait(false);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode) throw await FailureAsync(path, response, deadline.Token).ConfigureAwait(false);
                return await response.Content.ReadFromJsonAsync<TAnswer>(Json, deadline.Token).ConfigureAwait(false)
                    ?? throw new AuthorizationUnavailableException(path, "the service gave an empty answer");
            }
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AuthorizationUnavailableException(path, $"no answer within {_options.Deadline}", ex, isTransient: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new AuthorizationUnavailableException(path, "the service or the issuer could not be reached", ex, isTransient: true);
        }
        catch (JsonException ex)
        {
            throw new AuthorizationUnavailableException(path, "the answer could not be read", ex);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _signingIn.Dispose();
    }

    private async Task<HttpResponseMessage> SendAsync(string path, object question, Token token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_root, path)) { Content = JsonContent.Create(question, question.GetType(), options: Json) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        return await _http.SendAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>A refusal has a code, which the service sends with 403, 409 and 422. Anything else means there is no answer.</summary>
    private static async Task<Exception> FailureAsync(string path, HttpResponseMessage response, CancellationToken ct)
    {
        var status = response.StatusCode;
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest)
        {
            var problem = await response.Content.ReadFromJsonAsync<Problem>(Json, ct).ConfigureAwait(false);
            if (problem is { Code: { Length: > 0 } code }) return new AuthzRefusedException(code, problem.Detail ?? code);
            return new AuthorizationUnavailableException(path, $"the service refused the request ({(int)status}): {problem?.Detail}");
        }

        return new AuthorizationUnavailableException(path, $"the service answered {(int)status}", isTransient: IsTransient(status));
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;

    /// <param name="refused">A token that the service did not accept, which must not be used again.</param>
    private async Task<Token> TokenAsync(Token? refused, CancellationToken ct)
    {
        if (Usable(refused) is { } held) return held;
        await _signingIn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Somebody else may have signed in while this call waited.
            if (Usable(refused) is { } found) return found;
            var signedIn = await SignInAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _token, signedIn);
            return signedIn;
        }
        finally
        {
            _signingIn.Release();
        }
    }

    private Token? Usable(Token? refused) =>
        Volatile.Read(ref _token) is { } token && !ReferenceEquals(token, refused) && _time.GetElapsedTime(token.From) < token.For ? token : null;

    private async Task<Token> SignInAsync(CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
        };
        if (!string.IsNullOrEmpty(_options.Scope)) form["scope"] = _options.Scope;

        var from = _time.GetTimestamp();
        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync(_options.TokenUrl, content, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new AuthorizationUnavailableException("signing in", $"the issuer answered {(int)response.StatusCode}", isTransient: IsTransient(response.StatusCode));
        var issued = await response.Content.ReadFromJsonAsync<Issued>(Json, ct).ConfigureAwait(false);
        if (issued is not { Value.Length: > 0, LivesFor: > 0 }) throw new AuthorizationUnavailableException("signing in", "the issuer gave no usable token");

        // A new token is fetched a little early, so that one is not sent in its last moments: a minute, or a fifth of a short life.
        var life = TimeSpan.FromSeconds(issued.LivesFor);
        var margin = TimeSpan.FromSeconds(Math.Min(60, life.TotalSeconds / 5));
        return new Token(issued.Value, from, life - margin);
    }

    private sealed record Token(string Value, long From, TimeSpan For);

    private sealed record Issued([property: JsonPropertyName("access_token")] string? Value, [property: JsonPropertyName("expires_in")] int LivesFor);

    private sealed record Problem(string? Code, string? Detail);
}
