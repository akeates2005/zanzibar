using Poc.Application.Authorization;

namespace Poc.Application.Common;

/// <summary>The object does not exist, or the caller may not know that it does. Maps to HTTP 404.</summary>
public sealed class NotFoundException(string what) : Exception($"{what} was not found.");

/// <summary>The request conflicts with current state (children exist, concurrent edit). Maps to HTTP 409.</summary>
public sealed class ConflictException : Exception
{
    public ConflictException(string message)
        : base(message)
    {
    }

    public ConflictException(string message, Exception inner)
        : base(message, inner)
    {
    }

    /// <summary>A stable code for conflicts a client may want to tell apart; <c>null</c> for the ordinary ones.</summary>
    public string? Code { get; init; }
}

/// <summary>A rule the schema cannot express, or a malformed grant, refused before anything was written. Maps to 422.</summary>
public sealed class RuleViolationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>A team's service named a type outside what it may use. Maps to 403 with the code <c>out_of_scope</c>.</summary>
public sealed class OutOfScopeException(string team, string type)
    : Exception($"The '{team}' team's service may not use the type '{type}'.");

/// <summary>The caller lacks a permission the command requires. Maps to 403 naming <see cref="Permission"/>.</summary>
public sealed class PermissionDeniedException(string permission, ResourceRef resource)
    : Exception($"Missing permission '{permission}' on {resource}.")
{
    public string Permission { get; } = permission;

    public ResourceRef Resource { get; } = resource;
}
