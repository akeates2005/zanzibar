using Poc.Application.Authorization;

namespace Poc.AuthzClient;

/// <summary>
/// <see cref="IAuthorizer"/> over the platform service. Answers are fully consistent, or at least as fresh as a write.
/// Every failure throws, so a question that got no answer is never a yes.
/// </summary>
internal sealed class ServiceAuthorizer(ServiceConnection service, string? zedToken = null) : IAuthorizer, IAuthorizerAtRevision
{
    public IAuthorizer AtLeastAsFreshAs(string zedToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zedToken);
        return new ServiceAuthorizer(service, zedToken);
    }

    public async Task<bool> CheckAsync(SubjectRef subject, string permission, ResourceRef resource, CancellationToken ct) =>
        (await CheckManyAsync(subject, resource, [permission], ct).ConfigureAwait(false))[permission];

    public async Task<IReadOnlyDictionary<string, bool>> CheckManyAsync(
        SubjectRef subject, ResourceRef resource, IReadOnlyCollection<string> permissions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        string[] asked = [.. permissions.Distinct(StringComparer.Ordinal)];
        if (asked.Length == 0) return new Dictionary<string, bool>();

        var answer = await service.AskAsync<CheckResponse>("check", new CheckRequest(subject.ToDto(), resource.ToDto(), asked, zedToken), ct).ConfigureAwait(false);
        var held = new Dictionary<string, bool>(asked.Length, StringComparer.Ordinal);
        foreach (var permission in asked)
        {
            // A missing answer is a failure of the service, never an implicit "no" that would hide it.
            if (answer.Permissions is null || !answer.Permissions.TryGetValue(permission, out var holds))
                throw new AuthorizationUnavailableException("check", $"the service did not answer for '{permission}'");
            held[permission] = holds;
        }

        return held;
    }

    public async Task<IReadOnlyList<string>> LookupResourcesAsync(SubjectRef subject, string resourceType, string permission, CancellationToken ct) =>
        (await service.AskAsync<LookupResourcesResponse>(
            "lookup-resources", new LookupResourcesRequest(subject.ToDto(), resourceType, permission, zedToken), ct).ConfigureAwait(false)).Ids
        ?? throw new AuthorizationUnavailableException("lookup-resources", "the service gave no list");

    public async Task<IReadOnlyList<SubjectRef>> LookupSubjectsAsync(ResourceRef resource, string permission, string subjectType, CancellationToken ct)
    {
        var answer = await service.AskAsync<LookupSubjectsResponse>(
            "lookup-subjects", new LookupSubjectsRequest(resource.ToDto(), permission, subjectType, zedToken), ct).ConfigureAwait(false);
        return answer.Ids is null
            ? throw new AuthorizationUnavailableException("lookup-subjects", "the service gave no list")
            : [.. answer.Ids.Select(id => new SubjectRef(subjectType, id))];
    }
}
