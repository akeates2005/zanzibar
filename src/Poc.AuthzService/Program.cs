using System.Security.Claims;
using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Registry;
using Poc.AuthzClient;
using Poc.AuthzService;
using Poc.Hosting;
using Poc.Infrastructure.SpiceDb;

// The platform's authorisation service: the only way a team's program reaches the engine (DECISIONS.md, "Platform service").
// It keeps nothing of its own, so several copies can run side by side.
var app = AuthzServiceApp.Build(args);
await app.RunAsync();

namespace Poc.AuthzService
{
    public static partial class AuthzServiceApp
    {
        private const int MostPermissionsPerCheck = 100;
        private const long LargestRequest = 256 * 1024;

        public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
        {
            var builder = WebApplication.CreateBuilder(args);
            var engine = new SpiceDbOptions();
            builder.Configuration.GetSection("Poc:SpiceDb").Bind(engine);
            var clientClaim = builder.Configuration["Authentication:ClientIdClaim"] is { Length: > 0 } name
                ? name
                : throw new InvalidOperationException("Authentication:ClientIdClaim is not configured.");

            builder.AddTokens(principal => Refuse(principal, clientClaim));
            builder.AddTracing("zanzibar-authz-service");
            builder.AddProblems();
            builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = LargestRequest);

            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSpiceDbAuthorization(engine);
            builder.Services.AddSingleton<IRelationshipReader>(sp => sp.GetRequiredService<IRelationshipStore>());
            builder.Services.AddSingleton<AccessModelSource>();
            builder.Services.AddSingleton<ObjectHierarchy>();
            builder.Services.AddSingleton<StructuralRules>();
            builder.Services.AddSingleton<ClientScope>();
            builder.Services.AddSingleton<TeamReads>();
            builder.Services.AddSingleton<TeamWrites>();
            configure?.Invoke(builder);

            var app = builder.Build();
            app.UseExceptionHandler();
            app.UseStatusCodePages();
            app.UseAuthentication();
            app.UseAuthorization();

            app.MapGet("/health", HealthAsync).AllowAnonymous();
            Map(app.MapGroup("/v1").RequireAuthorization(), clientClaim);
            return app;
        }

        /// <summary>
        /// The client id says which program is calling. A token issued to a program on behalf of a signed-in person names that
        /// program too, so one that carries a user is refused: the person's rights are not the program's.
        /// </summary>
        private static string? Refuse(ClaimsPrincipal principal, string clientClaim)
        {
            if (principal.HasClaim(c => c.Type is UserTokens.UserIdClaim)) return "The token is a person's. A program signs in as itself.";
            return principal.FindAll(clientClaim).Select(c => c.Value).ToList() is [var client] && EngineObjectId.IsValid(client)
                ? null
                : $"The token has no usable {clientClaim} claim.";
        }

        /// <summary>Healthy means the engine answers and holds a schema. It says nothing about any one team.</summary>
        private static async Task<IResult> HealthAsync(AccessModelSource accessModel, CancellationToken ct) =>
            (await accessModel.LoadAsync(ClientScope.ReadLifetime, ct).ConfigureAwait(false)).IsLoaded
                ? Results.Ok(new { status = "ok" })
                : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Not ready", detail: "The engine holds no schema.");

        private static void Map(RouteGroupBuilder v1, string clientClaim)
        {
            string Client(ClaimsPrincipal caller) => caller.FindFirst(clientClaim)!.Value;

            v1.MapPost("/check", async (CheckRequest body, ClaimsPrincipal caller, TeamReads reads, CancellationToken ct) =>
            {
                var permissions = body.Permissions is { Count: > 0 and <= MostPermissionsPerCheck } some && some.All(p => !string.IsNullOrWhiteSpace(p))
                    ? some
                    : throw new BadHttpRequestException($"'permissions' must name 1 to {MostPermissionsPerCheck} permissions.");
                return new CheckResponse(await reads.CheckAsync(
                    Client(caller), Subject(body.Subject, "subject"), Object(body.Resource, "resource"), permissions, body.ZedToken, ct));
            });

            v1.MapPost("/lookup-resources", async (LookupResourcesRequest body, ClaimsPrincipal caller, TeamReads reads, CancellationToken ct) =>
                new LookupResourcesResponse(await reads.LookupResourcesAsync(
                    Client(caller), Subject(body.Subject, "subject"), Required(body.ResourceType, "resourceType"), Required(body.Permission, "permission"), body.ZedToken, ct)));

            v1.MapPost("/lookup-subjects", async (LookupSubjectsRequest body, ClaimsPrincipal caller, TeamReads reads, CancellationToken ct) =>
            {
                var found = await reads.LookupSubjectsAsync(
                    Client(caller), Object(body.Resource, "resource"), Required(body.Permission, "permission"), Required(body.SubjectType, "subjectType"), body.ZedToken, ct);
                return new LookupSubjectsResponse([.. found.Select(s => s.Id)]);
            });

            v1.MapPost("/relationships/read", async (ReadRelationshipsRequest body, ClaimsPrincipal caller, TeamReads reads, CancellationToken ct) =>
            {
                if (body.SubjectType is null && (body.SubjectId is not null || body.SubjectRelation is not null))
                    throw new BadHttpRequestException("'subjectType' is required with a subject id or relation.");
                var subject = body.SubjectType is null ? null : new SubjectFilter(Required(body.SubjectType, "subjectType"), body.SubjectId, body.SubjectRelation);
                var filter = new RelationshipFilter(Required(body.ResourceType, "resourceType"), body.ResourceId, body.Relation, subject);
                var found = await reads.ReadAsync(Client(caller), filter, ct);
                return new ReadRelationshipsResponse([.. found.Select(t => new RelationshipDto(
                    new ObjectDto(t.Resource.Type, t.Resource.Id), t.Relation, new SubjectDto(t.Subject.Type, t.Subject.Id, t.Subject.Relation)))]);
            });

            v1.MapPost("/relationships/write", async (RelationshipDto body, ClaimsPrincipal caller, TeamWrites writes, ILogger<TeamWrites> log, CancellationToken ct) =>
            {
                var (client, tuple) = (Client(caller), Tuple(body));
                var token = await writes.WriteAsync(client, tuple, ct);
                LogWritten(log, client, tuple);
                return new WriteResponse(token);
            });

            v1.MapPost("/relationships/delete", async (RelationshipDto body, ClaimsPrincipal caller, TeamWrites writes, ILogger<TeamWrites> log, CancellationToken ct) =>
            {
                var (client, tuple) = (Client(caller), Tuple(body));
                var token = await writes.DeleteAsync(client, tuple, ct);
                LogDeleted(log, client, tuple);
                return new WriteResponse(token);
            });

            v1.MapPost("/objects/delete", async (ObjectDto body, ClaimsPrincipal caller, TeamWrites writes, ILogger<TeamWrites> log, CancellationToken ct) =>
            {
                var (client, resource) = (Client(caller), Object(body, "object"));
                var token = await writes.DeleteObjectAsync(client, resource, ct);
                LogObjectDeleted(log, client, resource);
                return new WriteResponse(token);
            });
        }

        private static string Required(string? value, string name) =>
            string.IsNullOrWhiteSpace(value) ? throw new BadHttpRequestException($"'{name}' is required.") : value;

        private static ResourceRef Object(ObjectDto? dto, string name) => new(Required(dto?.Type, $"{name}.type"), Required(dto?.Id, $"{name}.id"));

        private static SubjectRef Subject(SubjectDto? dto, string name) =>
            new(Required(dto?.Type, $"{name}.type"), Required(dto?.Id, $"{name}.id"), string.IsNullOrEmpty(dto?.Relation) ? null : dto.Relation);

        private static Relationship Tuple(RelationshipDto dto) =>
            new(Object(dto.Resource, "resource"), Required(dto.Relation, "relation"), Subject(dto.Subject, "subject"));

        [LoggerMessage(EventId = 80, Level = LogLevel.Information, Message = "{Client} wrote {Tuple}")]
        private static partial void LogWritten(ILogger logger, string client, Relationship tuple);

        [LoggerMessage(EventId = 81, Level = LogLevel.Information, Message = "{Client} removed {Tuple}")]
        private static partial void LogDeleted(ILogger logger, string client, Relationship tuple);

        [LoggerMessage(EventId = 82, Level = LogLevel.Information, Message = "{Client} removed every tuple of {Resource}")]
        private static partial void LogObjectDeleted(ILogger logger, string client, ResourceRef resource);
    }
}

/// <summary>Internal, as in the stub issuer: the tests reference several web projects, and host this one through its builder.</summary>
internal partial class Program;
