using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Poc.Infrastructure.SpiceDb;

namespace Poc.Hosting;

/// <summary>The web edge that the API and the platform service share, so that a token or an error cannot mean two things.</summary>
public static class WebEdge
{
    /// <summary>
    /// The standard JWT bearer handler, so moving to a real issuer is a configuration change. Every route needs a token unless it
    /// says otherwise.
    /// </summary>
    /// <param name="builder">The host being built.</param>
    /// <param name="refuse">Given a token that is otherwise valid, why to refuse it, or <c>null</c> to accept it.</param>
    public static void AddTokens(this WebApplicationBuilder builder, Func<ClaimsPrincipal, string?> refuse)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(refuse);
        var config = builder.Configuration;
        var authority = config["Authentication:Authority"];
        if (string.IsNullOrWhiteSpace(authority))
            throw new InvalidOperationException("Authentication:Authority is not configured. Point it at the token issuer (the stub in development, B2C later).");
        var audience = config["Authentication:Audience"] ?? throw new InvalidOperationException("Authentication:Audience is not configured.");

        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = authority;
                options.Audience = audience;
                // Where to fetch discovery and keys from, when that differs from the public authority that tokens name as their issuer
                // (for example inside a container network, where the issuer is reached as http://issuer:5090 but browsers see localhost).
                if (config["Authentication:MetadataAddress"] is { Length: > 0 } metadataAddress) options.MetadataAddress = metadataAddress;
                options.RequireHttpsMetadata = config.GetValue("Authentication:RequireHttpsMetadata", true);
                options.MapInboundClaims = false; // keep claim names exactly as issued
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "name",
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if ((context.Principal is null ? "The token names nobody." : refuse(context.Principal)) is { } reason) context.Fail(reason);
                        return Task.CompletedTask;
                    },
                };
            });
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }

    /// <summary>A span per SpiceDB call, joined to the request that caused it (PRD: Observability).</summary>
    public static void AddTracing(this WebApplicationBuilder builder, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var config = builder.Configuration;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing.AddSource(SpiceDbTelemetry.ActivitySourceName)
                    .AddAspNetCoreInstrumentation(o => o.Filter = context => !context.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal));
                // Export only where asked: OTLP when an endpoint is configured (the standard OTEL_EXPORTER_OTLP_ENDPOINT), console on request.
                if (!string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_ENDPOINT"])) tracing.AddOtlpExporter();
                if (config.GetValue("Telemetry:Console", false)) tracing.AddConsoleExporter();
            });

        // Framework request logs print the full URL, and the user search puts what the person typed (possibly an email address) in
        // the query string. Keep them off whatever the configuration says: no email address is ever logged (PRD).
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
    }

    /// <summary>Every error is an RFC 9457 problem with a trace id. The engine failing is always 503, never a pass.</summary>
    public static void AddProblems(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
        {
            c.ProblemDetails.Extensions["traceId"] = System.Diagnostics.Activity.Current?.Id ?? c.HttpContext.TraceIdentifier;
        });
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
    }
}
