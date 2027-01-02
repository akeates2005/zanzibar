using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Poc.Application.Authorization;
using Poc.Shipping.Schema;

namespace Poc.Shipping;

public sealed record NewParcel(string? CustomerId, string? Description);

public sealed record ParcelDto(string Id, string CustomerId, string Description);

public sealed record PendingParcel(string Id, bool AuthorisationPending);

/// <summary>
/// Parcels. Every decision about who may do what is the platform's answer; this service keeps no roles of its own. A caller
/// who may not view a thing is told it does not exist.
/// </summary>
public static class ParcelEndpoints
{
    public const string UserIdClaim = "extension_userId";

    private static readonly string[] CreatePermissions = [CustomerSchema.Permissions.View, CustomerSchema.Permissions.CreateChild];
    private static readonly string[] DeletePermissions = [ParcelSchema.Permissions.View, ParcelSchema.Permissions.Delete];

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/parcels", CreateAsync);
        routes.MapGet("/parcels", ListAsync);
        routes.MapGet("/parcels/{id}", GetAsync);
        routes.MapDelete("/parcels/{id}", DeleteAsync);
    }

    private static async Task<IResult> CreateAsync(
        NewParcel body, ClaimsPrincipal user, IAuthorizer platform, ParcelOutbox outbox,
        IDbContextFactory<ShippingDbContext> factory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.CustomerId) || string.IsNullOrWhiteSpace(body.Description))
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "customerId and description are required.");

        var held = await platform.CheckManyAsync(Caller(user), new ResourceRef(CustomerSchema.Type, body.CustomerId), CreatePermissions, ct);
        if (!held[CustomerSchema.Permissions.View]) return NotFound();
        if (!held[CustomerSchema.Permissions.CreateChild]) return Forbidden(CustomerSchema.Permissions.CreateChild);

        var parcel = new Parcel { Id = Guid.NewGuid().ToString("N"), CustomerId = body.CustomerId, Description = body.Description, CreatedBy = Caller(user).Id };
        var change = new ParcelChange { Kind = ParcelChangeKind.Register, ParcelId = parcel.Id, CustomerId = parcel.CustomerId };
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            db.Parcels.Add(parcel);
            db.Changes.Add(change);
            await db.SaveChangesAsync(ct);
        }

        var sent = await SendAsync(change, outbox, factory, ct);
        if (sent.RefusedCode is { } code)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The platform refused the parcel.",
                extensions: new Dictionary<string, object?> { ["code"] = code });
        }

        return sent.Delivered
            ? Results.Created($"/parcels/{parcel.Id}", ToDto(parcel))
            : Results.Json(new PendingParcel(parcel.Id, true), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user, IAuthorizer platform, IDbContextFactory<ShippingDbContext> factory, CancellationToken ct)
    {
        var visible = await platform.LookupResourcesAsync(Caller(user), ParcelSchema.Type, ParcelSchema.Permissions.View, ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        var parcels = await db.Parcels.AsNoTracking().Where(p => visible.Contains(p.Id)).OrderBy(p => p.Id).ToListAsync(ct);
        return Results.Ok(parcels.Select(ToDto));
    }

    private static async Task<IResult> GetAsync(
        string id, ClaimsPrincipal user, IAuthorizer platform, IDbContextFactory<ShippingDbContext> factory, CancellationToken ct)
    {
        // Asked before the database is read, so an outage looks the same whether or not the parcel exists.
        if (!await platform.CheckAsync(Caller(user), ParcelSchema.Permissions.View, new ResourceRef(ParcelSchema.Type, id), ct)) return NotFound();

        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Parcels.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) is { } parcel
            ? Results.Ok(ToDto(parcel))
            : NotFound();
    }

    private static async Task<IResult> DeleteAsync(
        string id, ClaimsPrincipal user, IAuthorizer platform, ParcelOutbox outbox,
        IDbContextFactory<ShippingDbContext> factory, CancellationToken ct)
    {
        var held = await platform.CheckManyAsync(Caller(user), new ResourceRef(ParcelSchema.Type, id), DeletePermissions, ct);
        if (!held[ParcelSchema.Permissions.View]) return NotFound();
        if (!held[ParcelSchema.Permissions.Delete]) return Forbidden(ParcelSchema.Permissions.Delete);

        ParcelChange change;
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            if (await db.Parcels.SingleOrDefaultAsync(p => p.Id == id, ct) is not { } parcel) return NotFound();
            change = new ParcelChange { Kind = ParcelChangeKind.Remove, ParcelId = parcel.Id, CustomerId = parcel.CustomerId };
            db.Parcels.Remove(parcel);
            db.Changes.Add(change);
            await db.SaveChangesAsync(ct);
        }

        var sent = await SendAsync(change, outbox, factory, ct);
        return sent is { Delivered: true, RefusedCode: null }
            ? Results.NoContent()
            : Results.Json(new PendingParcel(id, true), statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>Tries to send the change now, and says how far it got.</summary>
    private static async Task<ParcelChange> SendAsync(
        ParcelChange change, ParcelOutbox outbox, IDbContextFactory<ShippingDbContext> factory, CancellationToken ct)
    {
        await outbox.FlushAsync(ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Changes.AsNoTracking().SingleAsync(c => c.Sequence == change.Sequence, ct);
    }

    private static SubjectRef Caller(ClaimsPrincipal user) =>
        SubjectRef.User(user.FindFirst(UserIdClaim)?.Value ?? throw new UnauthorizedAccessException("No user id in the token."));

    private static ParcelDto ToDto(Parcel parcel) => new(parcel.Id, parcel.CustomerId, parcel.Description);

    private static IResult NotFound() => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found");

    private static IResult Forbidden(string permission) => Results.Problem(
        statusCode: StatusCodes.Status403Forbidden, title: "Forbidden",
        extensions: new Dictionary<string, object?> { ["permission"] = permission });
}
