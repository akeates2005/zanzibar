namespace Poc.Api.Contracts;

public sealed record PlatformCheckRequest(string? UserId, string? ResourceType, string? ResourceId, IReadOnlyList<string>? Permissions);

public sealed record PlatformCheckResponse(IReadOnlyDictionary<string, bool> Permissions);

public sealed record PlatformLookupRequest(string? UserId, string? ResourceType, string? Permission);

public sealed record PlatformLookupResponse(IReadOnlyList<string> Ids);

public sealed record PlatformObjectRequest(string? Type, string? Id, string? ParentType, string? ParentId);

public sealed record PlatformObjectResponse(string Type, string Id);
