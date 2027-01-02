using System.Text.Json.Serialization;
using Poc.AccessManagement;
using Poc.Api.Endpoints;
using Poc.Api.Hosting;
using Poc.Api.Security;
using Poc.Application.Common;
using Poc.Domain.Common;
using Poc.Hosting;
using Poc.Infrastructure;
using OpenApi = Microsoft.OpenApi;

// Commands, not the API: each reads the same configuration (its own options are not configuration, so they are left out) and exits.
if (args is [BootstrapCommand.Verb, ..])
    return await BootstrapCommand.RunAsync(args[1..], WebApplication.CreateBuilder().Configuration, Console.Out, Console.Error);
if (args is [DeploySchemaCommand.Verb, ..])
    return await DeploySchemaCommand.RunAsync(args[1..], WebApplication.CreateBuilder().Configuration, Console.Out, Console.Error);
if (args is [SyncRegistryCommand.Verb, ..])
    return await SyncRegistryCommand.RunAsync(args[1..], WebApplication.CreateBuilder().Configuration, Console.Out, Console.Error);
if (args is [SchemaConstantsCommand.Verb, ..])
    return await SchemaConstantsCommand.RunAsync(args[1..], Console.Out, Console.Error);

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---- Configuration: every environment-specific value comes from configuration, never from code -------------------
var pocOptions = PocConfiguration.Load(config);

// ---- Authentication ----------------------------------------------------------------------------------------------
builder.AddTokens(principal =>
{
    // The internal user id is the only identity the engine sees. A token without it is rejected, and `sub` is never a
    // fallback (PRD: Token contents).
    var userId = principal.FindFirst(CurrentUser.UserIdClaim)?.Value;
    return string.IsNullOrWhiteSpace(userId) || userId == Actor.SystemUserId || !IsWellFormedId(userId)
        ? $"The token has no usable {CurrentUser.UserIdClaim} claim."
        : null;
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(config["Cors:WebOrigin"] ?? "http://localhost:5173")
    .WithHeaders("Authorization", "Content-Type")
    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")));

// ---- Application ------------------------------------------------------------------------------------------------
builder.Services.AddPocInfrastructure(pocOptions);
builder.Services.AddAccessManagement();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<ResourceAccess>();
builder.Services.AddScoped<AccessFilter>();
builder.Services.AddScoped<ObjectViews>();
builder.Services.AddScoped<AuthContext>();
builder.Services.AddHostedService<StartupHostedService>();

builder.AddTracing("zanzibar-poc-api");
builder.AddProblems();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    // A number must be sent as a JSON number. The web default also accepts "5", and .NET 10's OpenAPI generator
    // describes that as "integer or string", which would widen every number in the client's types (DECISIONS.md, ".NET 10").
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddOpenApi(o =>
{
    // Kept at OpenAPI 3.0 (the .NET 10 default is 3.1) so web/openapi.json and the client's generated types do not
    // change with the framework move. Moving to 3.1 is a change of its own (DECISIONS.md, ".NET 10").
    o.OpenApiVersion = OpenApi.OpenApiSpecVersion.OpenApi3_0;
    o.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "Zanzibar proof of concept API";
        document.Info.Version = "v1";
        document.Components ??= new();
        document.Components.SecuritySchemes ??= new Dictionary<string, OpenApi.IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["bearer"] = new OpenApi.OpenApiSecurityScheme
        {
            Type = OpenApi.SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
        };
        // Microsoft.OpenApi 2.x has no Nullable flag: a nullable property's type includes Null, and the 3.0 writer
        // turns that into "nullable": true.
        const OpenApi.JsonSchemaType NullableString = OpenApi.JsonSchemaType.String | OpenApi.JsonSchemaType.Null;
        document.Components.Schemas ??= new Dictionary<string, OpenApi.IOpenApiSchema>();
        document.Components.Schemas["Problem"] = new OpenApi.OpenApiSchema
        {
            Type = OpenApi.JsonSchemaType.Object,
            Description = "RFC 9457 problem details.",
            Properties = new Dictionary<string, OpenApi.IOpenApiSchema>
            {
                ["type"] = new OpenApi.OpenApiSchema { Type = NullableString },
                ["title"] = new OpenApi.OpenApiSchema { Type = OpenApi.JsonSchemaType.String },
                ["status"] = new OpenApi.OpenApiSchema { Type = OpenApi.JsonSchemaType.Integer, Format = "int32" },
                ["detail"] = new OpenApi.OpenApiSchema { Type = NullableString },
                ["traceId"] = new OpenApi.OpenApiSchema { Type = NullableString },
                ["permission"] = new OpenApi.OpenApiSchema { Type = NullableString, Description = "Present on 403: the permission the caller lacks." },
                ["code"] = new OpenApi.OpenApiSchema { Type = NullableString, Description = "Present on 422, and on a 409 that has one: a stable code." },
            },
        };
        document.Security ??= [];
        document.Security.Add(new OpenApi.OpenApiSecurityRequirement
        {
            [new OpenApi.OpenApiSecuritySchemeReference("bearer", document)] = [],
        });
        return Task.CompletedTask;
    });
    o.AddOperationTransformer((operation, context, _) =>
    {
        // Every /api operation can answer with an RFC 9457 problem; describe it so generated clients can type their errors.
        if (context.Description.RelativePath?.StartsWith("api/", StringComparison.Ordinal) != true) return Task.CompletedTask;
        var problem = new OpenApi.OpenApiMediaType { Schema = new OpenApi.OpenApiSchemaReference("Problem", context.Document) };
        operation.Responses ??= [];
        foreach (var (status, text) in new[]
                 {
                     ("400", "Malformed request"), ("401", "Not signed in"), ("403", "Missing permission (named in the problem)"),
                     ("404", "No such object, or not visible to the caller"), ("409", "Conflicts with current state"),
                     ("422", "Refused by a rule (code in the problem)"), ("503", "Authorisation service unavailable or system starting"),
                 })
        {
            operation.Responses.TryAdd(status, new OpenApi.OpenApiResponse
            {
                Description = text,
                Content = new Dictionary<string, OpenApi.OpenApiMediaType> { ["application/problem+json"] = problem },
            });
        }

        return Task.CompletedTask;
    });
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// The built client, when one is present (the container image puts it in wwwroot): static files plus a fallback to index.html
// so client-side routes survive a reload. The fallback never answers for /api, /health or the API description, which must keep
// returning JSON problems rather than a web page.
var webRoot = app.Environment.WebRootPath;
var serveClient = webRoot is not null && File.Exists(Path.Combine(webRoot, "index.html"));
if (serveClient)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.UseCors();
app.UseMiddleware<ReadinessMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

// Everything under /api requires a signed-in user and passes through the one enforcement filter.
var api = app.MapGroup("/api").RequireAuthorization().AddEndpointFilter<AccessFilter>();
BrowseEndpoints.Map(api);
ObjectEndpoints.Map(api);
AccessEndpoints.Map(api);
GroupEndpoints.Map(api);
SystemEndpoints.Map(api);

SystemEndpoints.MapHealth(app);
app.MapOpenApi().AllowAnonymous().WithMetadata(new AccessRequirement.Anonymous("The API description contains no data."));

if (serveClient)
{
    app.MapFallbackToFile("{*path:nonfile:regex(^(?!api/|api$|health|openapi/).*)}", "index.html").AllowAnonymous()
        .WithMetadata(new AccessRequirement.Anonymous("The built client's entry page: static, no data."));
}

await app.RunAsync();
return 0;

static bool IsWellFormedId(string id)
{
    try
    {
        EntityId.Validate(id, "user id");
        return true;
    }
    catch (DomainRuleException)
    {
        return false;
    }
}

/// <summary>Exposed so integration tests can host the real application.</summary>
public partial class Program;
