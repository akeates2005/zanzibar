using Poc.Api.Contracts;
using Poc.Api.Security;
using Poc.Application.Authorization;
using Poc.Application.Platform;
using Poc.Infrastructure;

namespace Poc.Api.Endpoints;

/// <summary>What a team's service calls. Only a registered service's token gets in; each call is limited to its scope.</summary>
public static class PlatformEndpoints
{
    public const string Prefix = "/platform/v1";

    private static readonly AccessRequirement.ServiceCaller Caller = new("A registered team service, limited to its own and shared types.");

    public static void Map(RouteGroupBuilder platform)
    {
        platform.MapPost("/check", async (PlatformCheckRequest body, TeamAccessService access, HttpContext http, PocOptions options, CancellationToken ct) =>
        {
            var held = await access.CheckAsync(
                http.CallingTeam(options), Results2.Require(body.UserId, "userId"),
                new ResourceRef(Results2.Require(body.ResourceType, "resourceType"), Results2.Require(body.ResourceId, "resourceId")),
                body.Permissions ?? [], ct);
            return Results.Ok(new PlatformCheckResponse(held));
        }).WithName("PlatformCheck").WithTags("Platform").Requires(Caller).Produces<PlatformCheckResponse>();

        platform.MapPost("/lookup", async (PlatformLookupRequest body, TeamAccessService access, HttpContext http, PocOptions options, CancellationToken ct) =>
        {
            var ids = await access.LookupAsync(
                http.CallingTeam(options), Results2.Require(body.UserId, "userId"), Results2.Require(body.ResourceType, "resourceType"),
                Results2.Require(body.Permission, "permission"), ct);
            return Results.Ok(new PlatformLookupResponse(ids));
        }).WithName("PlatformLookup").WithTags("Platform").Requires(Caller).Produces<PlatformLookupResponse>();

        platform.MapPut("/objects", async (PlatformObjectRequest body, TeamObjectService objects, HttpContext http, PocOptions options, CancellationToken ct) =>
        {
            var resource = new ResourceRef(Results2.Require(body.Type, "type"), Results2.Require(body.Id, "id"));
            var pending = await objects.RegisterAsync(
                http.CallingTeam(options), resource,
                new ResourceRef(Results2.Require(body.ParentType, "parentType"), Results2.Require(body.ParentId, "parentId")), ct);
            return Results2.Ok(new PlatformObjectResponse(resource.Type, resource.Id), resource.Id, pending);
        }).WithName("PlatformRegisterObject").WithTags("Platform").Requires(Caller).Produces<PlatformObjectResponse>();

        // Named in the query string, as every object is: a type such as `shipping/parcel` contains a slash.
        platform.MapDelete("/objects", async (string? type, string? id, TeamObjectService objects, HttpContext http, PocOptions options, CancellationToken ct) =>
        {
            var resource = new ResourceRef(Results2.Require(type, "type"), Results2.Require(id, "id"));
            return Results2.Deleted(resource.Id, await objects.RemoveAsync(http.CallingTeam(options), resource, ct));
        }).WithName("PlatformRemoveObject").WithTags("Platform").Requires(Caller).Produces(StatusCodes.Status204NoContent);
    }
}
