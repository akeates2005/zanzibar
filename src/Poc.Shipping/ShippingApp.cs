using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Poc.Application.Authorization;
using Poc.AuthzClient;

namespace Poc.Shipping;

/// <summary>
/// Builds the shipping service. A method rather than top-level statements, so that a test can host it beside the platform
/// without two <c>Program</c> types colliding.
/// </summary>
public static class ShippingApp
{
    /// <param name="args">Command-line settings.</param>
    /// <param name="configure">Lets a test replace the server, or break the connection to the platform.</param>
    public static async Task<WebApplication> BuildAsync(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ApplicationName = typeof(ShippingApp).Assembly.GetName().Name });
        var config = builder.Configuration;

        var authority = config["Authentication:Authority"] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException("Authentication:Authority is not configured.");
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.Authority = authority;
            options.Audience = config["Authentication:Audience"] ?? "poc-api";
            if (config["Authentication:MetadataAddress"] is { Length: > 0 } metadata) options.MetadataAddress = metadata;
            options.RequireHttpsMetadata = config.GetValue("Authentication:RequireHttpsMetadata", true);
            options.MapInboundClaims = false;
            options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    if (string.IsNullOrWhiteSpace(context.Principal?.FindFirst(ParcelEndpoints.UserIdClaim)?.Value))
                        context.Fail($"The token has no {ParcelEndpoints.UserIdClaim} claim.");
                    return Task.CompletedTask;
                },
            };
        });
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        // Everything this service knows about who may do what comes from the platform service, through these ports.
        var platform = new AuthzClientOptions();
        config.GetSection("Platform").Bind(platform);
        builder.Services.AddAuthzClient(platform);

        builder.Services.AddSingleton<ShippingDatabase>();
        builder.Services.AddDbContextFactory<ShippingDbContext>((sp, options) => options.UseSqlite(sp.GetRequiredService<ShippingDatabase>().ConnectionString));
        builder.Services.AddSingleton<ParcelOutbox>();
        builder.Services.AddHostedService<ParcelOutboxWorker>();
        builder.Services.AddProblemDetails();
        configure?.Invoke(builder);

        var app = builder.Build();

        // A platform that cannot answer is 503, never a pass; an id that no object can have is "no such thing".
        app.UseExceptionHandler(errors => errors.Run(context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, title) = error switch
            {
                AuthorizationUnavailableException or AuthzRefusedException { Code: AuthzRefusedException.OutOfScope } =>
                    (StatusCodes.Status503ServiceUnavailable, "Authorisation service unavailable"),
                AuthzRefusedException { Code: "invalid_object" } => (StatusCodes.Status404NotFound, "Not found"),
                UnauthorizedAccessException => (StatusCodes.Status401Unauthorized, "Unauthorized"),
                BadHttpRequestException => (StatusCodes.Status400BadRequest, "Bad request"),
                _ => (StatusCodes.Status500InternalServerError, "Unexpected error"),
            };
            return Results.Problem(statusCode: status, title: title).ExecuteAsync(context);
        }));
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        ParcelEndpoints.Map(app);

        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<ShippingDbContext>>().CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        return app;
    }
}
