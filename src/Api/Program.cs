using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using RedeNerd.Api.Infrastructure;
using RedeNerd.Api.Middleware;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.DependencyInjection;
using RedeNerd.Infrastructure;
using RedeNerd.Infrastructure.Providers;
using RedeNerd.Infrastructure.Logging;
using RedeNerd.Infrastructure.Persistence;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Container validation
//
// Stated explicitly instead of relying on the environment default, so the
// guarantee does not depend on which host is asking. In Development the whole
// graph is checked at build time (ValidateOnBuild) and no scoped service is
// reachable from the root provider (ValidateScopes): a singleton that depends on
// a scoped service, or on one nothing registered, kills the process at startup —
// where it is a two-line fix — instead of becoming a 500 on the first request
// that happens to reach it. Both already happened here: the launch service
// pointed at a process executor no one registered, and the DbContext options
// were scoped under singletons that needed them.
//
// Production keeps the platform default (no eager validation): a deployment that
// boots is already past the point where a missing registration helps anyone.
// ---------------------------------------------------------------------------
builder.Host.UseDefaultServiceProvider((context, options) =>
{
    options.ValidateScopes = context.HostingEnvironment.IsDevelopment();
    options.ValidateOnBuild = context.HostingEnvironment.IsDevelopment();
});

// ---------------------------------------------------------------------------
// Logging
//
// A redaction enricher sits on every log event. It is not a convention, it is a
// mechanism: a handler that logs a request object by accident still cannot emit a
// password or a provider key, because the property name is checked on the way out.
// ---------------------------------------------------------------------------
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "RedeNerd.Api")
    .Enrich.With(new RedactingEnricher())
    .WriteTo.Console(new RenderedCompactJsonFormatter())
    .CreateLogger();

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "RedeNerd.Api")
    .Enrich.With(new RedactingEnricher())
    .WriteTo.Console(new RenderedCompactJsonFormatter()));

try
{
    // -----------------------------------------------------------------------
    // Services
    // -----------------------------------------------------------------------
    builder.Services.AddApplication(builder.Configuration);
    builder.Services.AddInfrastructure(builder.Configuration);
    builder.Services.AddModpackProviders(builder.Configuration);

    builder.Services.AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });

    // -----------------------------------------------------------------------
    // Authentication, authorization and abuse limits
    //
    // Ordered deliberately: the handlers are registered before the policies that
    // consume them, and the rate limiter is in the pipeline before anything can
    // reach a controller.
    // -----------------------------------------------------------------------
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<RedeNerd.Application.Abstractions.IRequestContext, HttpRequestContext>();
    builder.Services.AddRedeNerdAuthentication(builder.Configuration);
    builder.Services.AddRedeNerdRateLimiting(builder.Configuration);

    builder.Services.AddProblemDetails(options =>
        options.CustomizeProblemDetails = context =>
        {
            // RFC 9457 trace id: the player can quote it and support can correlate
            // it with the server log, which is how §49 becomes workable.
            context.ProblemDetails.Extensions["correlationId"] =
                context.HttpContext.CorrelationId();
        });

    builder.Services.AddHealthChecks();
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
        .WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
        .AllowAnyHeader()
        .AllowAnyMethod()
        // No AllowCredentials here: the launcher authenticates with a bearer token
        // and the admin panel is same-origin. Neither needs a credentialed CORS
        // policy, so the wildcard-plus-credentials footgun is never reachable.
        .WithExposedHeaders("X-Correlation-Id")));

    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    });

    // Trust the reverse proxy for the client IP, but only from configured hops.
    // Trusting X-Forwarded-For from anywhere would let any caller forge the IP that
    // brute-force lockout buckets on.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
        {
            if (System.Net.IPAddress.TryParse(proxy, out var address))
            {
                options.KnownProxies.Add(address);
            }
        }
    });

    var app = builder.Build();

    app.UseForwardedHeaders();
    app.UseSerilogRequestLogging(options =>
    {
        // The request id is what makes a log line findable; it is attached to every
        // event through LogContext for the whole request lifetime.
        options.GetLevel = (httpContext, _, ex) =>
            ex is not null || httpContext.Response.StatusCode >= 500 ? LogEventLevel.Error : LogEventLevel.Debug;
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("CorrelationId", httpContext.CorrelationId());
            diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
        };
    });

    app.UseMiddleware<CorrelationIdMiddleware>();

    // Security headers before anything can produce a response (§11 control 15).
    app.Use(async (context, next) =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Content-Security-Policy"] =
            "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
        headers["Cache-Control"] = "no-store";

        await next();
    });

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseCors();
    app.UseRateLimiter();

    // Authentication runs after the rate limiter: a caller that has exhausted its
    // budget is turned away before any signature is verified, so a flood of
    // garbage tokens costs one dictionary lookup each instead of a crypto
    // operation and a database round trip.
    app.UseAuthentication();
    app.UseAuthorization();

    app.UseStatusCodePages();

    if (app.Environment.IsDevelopment())
    {
        app.MapGet("/", () => Results.Redirect("/health")).ExcludeFromDescription();
    }

    app.MapHealthChecks("/health", new() { Predicate = _ => false });
    app.MapHealthChecks("/ready", new()
    {
        Predicate = registration => registration.Tags.Contains("ready"),
    });

    app.MapGet("/api/version", (IClock clock) => Results.Ok(new
    {
        name = "RedeNerd API",
        version = typeof(Program).Assembly.GetName().Version?.ToString(),
        utc = clock.UtcNow,
    }));

    app.MapControllers();

    // -----------------------------------------------------------------------
    // Schema
    //
    // Applied at startup, from migrations only — never EnsureCreated (§10). A
    // process that cannot bring the schema up to date must not start serving:
    // a login attempt against a missing table is a 500 in front of a user, and a
    // 500 that means "the database is behind" is far harder to diagnose than one
    // that means "the API refused to start".
    // -----------------------------------------------------------------------
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
        await initializer.InitializeAsync();
    }

    Log.Information("RedeNerd API iniciado.");
    app.Run();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal("Falha ao iniciar a API: {Reason}", ex.Message);
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Exposed so the integration test host can reference the entry assembly.</summary>
public partial class Program;
