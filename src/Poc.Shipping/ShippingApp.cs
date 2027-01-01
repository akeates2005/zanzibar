using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Poc.Platform.Client;

namespace Poc.Shipping;

/// <summary>
/// Builds the shipping service. A method rather than top-level statements, so that a test can host it beside the platform
/// without two <c>Program</c> types colliding.
/// </summary>
public static class ShippingApp
{
    /// <param name="args">Command-line settings.</param>
    /// <param name="configure">Lets a test replace the server.</param>
    /// <param name="platformHandler">Lets a test carry calls to an in-process platform.</param>
    public static async Task<WebApplication> BuildAsync(
        string[] args, Action<WebApplicationBuilder>? configure = null, HttpMessageHandler? platformHandler = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ApplicationName = typeof(ShippingApp).Assembly.GetName().Name });
        configure?.Invoke(builder);
        var config = builder.Configuration;

        var authority = Required(config, "Authentication:Authority");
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

        var platformUrl = Address(config, "Platform:BaseUrl");
        var issuerUrl = Address(config, "Platform:TokenUrl");
        var clientId = Required(config, "Platform:ClientId");
        var timeout = config.GetValue("Platform:Timeout", TimeSpan.FromSeconds(5));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IServiceTokenSource>(sp =>
            new StubIssuerTokenSource(new HttpClient { BaseAddress = issuerUrl, Timeout = timeout }, clientId, sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(sp => new PlatformClient(
            new HttpClient(platformHandler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = platformUrl, Timeout = timeout },
            sp.GetRequiredService<IServiceTokenSource>()));

        builder.Services.AddSingleton<ShippingDatabase>();
        builder.Services.AddDbContextFactory<ShippingDbContext>((sp, options) => options.UseSqlite(sp.GetRequiredService<ShippingDatabase>().ConnectionString));
        builder.Services.AddSingleton<ParcelOutbox>();
        builder.Services.AddHostedService<ParcelOutboxWorker>();
        builder.Services.AddProblemDetails();

        var app = builder.Build();

        // A platform that cannot answer is 503, never a pass; a refusal of a name the user typed is "no such thing".
        app.UseExceptionHandler(errors => errors.Run(context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, title) = error switch
            {
                PlatformUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Authorisation service unavailable"),
                PlatformRefusedException { Code: "invalid_id" } => (StatusCodes.Status404NotFound, "Not found"),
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

    private static string Required(IConfiguration config, string key) =>
        config[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"{key} is not configured.");

    /// <summary>The service token travels on these, so plain HTTP must be asked for, and is for local use.</summary>
    private static Uri Address(IConfiguration config, string key)
    {
        var text = Required(config, key);
        if (!Uri.TryCreate(text.TrimEnd('/') + "/", UriKind.Absolute, out var address))
            throw new InvalidOperationException($"{key} is not an absolute URI.");
        if (address.Scheme != Uri.UriSchemeHttps && !config.GetValue("Platform:AllowInsecureTransport", false))
            throw new InvalidOperationException($"{key} is not https. Set Platform:AllowInsecureTransport for local use.");
        return address;
    }
}
