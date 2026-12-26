using ForgeVault.Api;
using ForgeVault.Api.Authentication;
using ForgeVault.Api.Authorization;
using ForgeVault.Api.Endpoints;
using ForgeVault.Api.Mcp;
using ForgeVault.Application.Auth;
using ForgeVault.Application.Authorization;
using ForgeVault.Application.Security;
using ForgeVault.Infrastructure.Auth;
using ForgeVault.Infrastructure.Authorization;
using ForgeVault.Infrastructure.Persistence;
using ForgeVault.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// Enum request/response fields (SecretType, EnvironmentKind, ...) are read/written as
// their string names (e.g. "ApiKey") rather than raw integers — matches what module 03/01
// specs show in every example payload.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddDbContext<ForgeVaultDbContext>(options =>
    options
        .UseNpgsql(builder.Configuration.GetConnectionString("ForgeVault"))
        .UseSnakeCaseNamingConvention());

// M3 (docs/architecture/IMPLEMENTATION_READINESS.md): login + JWT + refresh.
// Fails fast at startup (ValidateOnStart) if Jwt:SigningKey is missing/too short —
// same "don't serve traffic in a broken state" philosophy as LocalFileKeyProvider (M2).
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection("Jwt"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.Configure<MfaEnforcementOptions>(builder.Configuration.GetSection("Auth:Mfa"));
builder.Services.AddSingleton<IAuthorizationHandler, MfaAuthorizationHandler>();

builder.Services.AddScoped<IPasswordHasher, Pbkdf2PasswordHasher>();
builder.Services.AddScoped<ITotpService, TotpService>();
builder.Services.AddScoped<IAuthService, AuthService>();

// Login-screen reCAPTCHA: resolves keys from ForgeVault's own encrypted vault
// (project=forgevault / env=Production), with Recaptcha:* config as bootstrap fallback.
builder.Services.Configure<RecaptchaOptions>(builder.Configuration.GetSection("Recaptcha"));
builder.Services.AddScoped<IRecaptchaConfigProvider, VaultRecaptchaConfigProvider>();
builder.Services.AddHttpClient<IRecaptchaVerifier, RecaptchaVerifier>();

builder.Services.Configure<ForgeAuthOidcOptions>(builder.Configuration.GetSection(ForgeAuthOidcOptions.SectionName));
builder.Services.AddHttpClient(ForgeAuthOidcService.HttpClientName, client =>
    {
        client.Timeout = TimeSpan.FromSeconds(10);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
    });
builder.Services.AddSingleton<IForgeAuthOidcService>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var env = sp.GetRequiredService<IHostEnvironment>();
    var allowLoopbackHttp = env.IsDevelopment() || env.IsEnvironment("Testing");
    return new ForgeAuthOidcService(
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ForgeAuthOidcOptions>>(),
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<JwtOptions>>(),
        () => httpFactory.CreateClient(ForgeAuthOidcService.HttpClientName),
        allowLoopbackHttp,
        sp.GetRequiredService<ILogger<ForgeAuthOidcService>>());
});

// M5 (docs/architecture/IMPLEMENTATION_READINESS.md): RBAC over Project/Environment/Secret
// writes and the Secret reveal endpoint.
builder.Services.AddScoped<IPermissionChecker, PermissionChecker>();

// M2/M4 (docs/architecture/IMPLEMENTATION_READINESS.md): envelope encryption wired
// end-to-end. Singleton — LocalFileKeyProvider reads and validates the Master Key file
// once and caches it in memory for the process lifetime (docs/ForgeVault.md §13).
builder.Services.Configure<MasterKeyOptions>(builder.Configuration.GetSection("MasterKey"));
builder.Services.AddSingleton<IKeyManagementProvider, LocalFileKeyProvider>();
builder.Services.AddSingleton<IEnvelopeEncryptionService, AesGcmEnvelopeEncryptionService>();

// M7 (docs/architecture/IMPLEMENTATION_READINESS.md): a request authenticates as either a
// human (JwtBearer, a signed JWT from /auth/login) or a service account
// (ServiceAccountAuthenticationHandler, a raw "fv_sa_..." token, hash-checked against
// service_account_tokens) — a policy scheme picks the right handler per request by sniffing
// the bearer token's prefix, so both flow through the same `Authorization: Bearer <token>`
// header without a second, bespoke header convention.
const string SmartAuthScheme = "SmartAuth";

var jwtSection = builder.Configuration.GetSection("Jwt");
builder.Services
    .AddAuthentication(SmartAuthScheme)
    .AddPolicyScheme(SmartAuthScheme, "JWT or Service Account token", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            var header = context.Request.Headers.Authorization.ToString();
            var isServiceAccountToken = header.StartsWith("Bearer fv_sa_", StringComparison.Ordinal);
            return isServiceAccountToken
                ? ServiceAccountAuthenticationDefaults.AuthenticationScheme
                : JwtBearerDefaults.AuthenticationScheme;
        };
    })
    .AddJwtBearer(options =>
    {
        // Keep our own JWT claim names ("sub", "email") intact instead of letting the
        // handler remap them to the legacy ClaimTypes XML-schema URIs.
        options.MapInboundClaims = false;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var subject = context.Principal?.FindFirst("sub")?.Value;
                if (!Guid.TryParse(subject, out var userId))
                {
                    context.Fail("invalid_subject");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<ForgeVaultDbContext>();
                if (!await db.Users.AnyAsync(u => u.Id == userId && u.IsActive, context.HttpContext.RequestAborted))
                {
                    context.Fail("account_disabled");
                }
            },
        };

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtSection["Issuer"],
            ValidateAudience = true,
            ValidAudience = jwtSection["Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(jwtSection["SigningKey"] ?? string.Empty)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ServiceAccountAuthenticationHandler>(
        ServiceAccountAuthenticationDefaults.AuthenticationScheme, _ => { });

builder.Services.AddAuthorization(options =>
{
    // Applied to GET /secrets/{id}/value as of M6 — see ForgeVault.Api.Authorization.MfaRequirement.
    options.AddPolicy("RequireMfa", policy => policy.Requirements.Add(new MfaRequirement()));
});

// M8 (docs/modules/09_FORGEHUB_FORGEROUTER_MCP_INTEGRATION.md): native MCP server, same
// process/host as the REST API. Stateless Streamable HTTP is the SDK-recommended remote
// transport (no server-side session affinity needed). RequireAuthorization() below reuses
// SmartAuth as-is — a human JWT or a service:forgehub fv_sa_... token both work unchanged.
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<VaultTools>();

// Per-IP fixed-window rate limiter on auth endpoints (enabled in Production, disabled in
// appsettings.Development.json so local dev and automated tests are unaffected).
var rateLimitingEnabled = builder.Configuration.GetValue("RateLimiting:Enabled", true);
var authPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 15);
var authWindowSeconds = builder.Configuration.GetValue("RateLimiting:AuthWindowSeconds", 60);

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
    {
        if (!rateLimitingEnabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authPermitLimit,
            Window = TimeSpan.FromSeconds(authWindowSeconds),
            QueueLimit = 0,
        });
    });
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // API is bound only to 127.0.0.1:8080 and the private Docker Compose bridge network
    // behind nginx; clear default loopback-only proxy filters so X-Forwarded-For from nginx
    // is honored for per-client IP rate limiting.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

// Fail fast if the Master Key is missing/misconfigured — same philosophy as JwtOptions'
// ValidateOnStart above: don't start accepting traffic in a broken state
// (LocalFileKeyProvider's constructor throws if the file is absent or not permission 600).
app.Services.GetRequiredService<IKeyManagementProvider>();

// Host-local provisioning (no HTTP route) -- see HostBootstrap for why this is safe.
if (args.Length > 0 && args[0] == HostBootstrap.Command)
{
    System.Environment.ExitCode = await HostBootstrap.RunAsync(args[1..], app.Services);
    return;
}

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseExceptionHandler(errorApp =>
    {
        errorApp.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new ErrorResponse("internal_server_error"));
        });
    });
}

app.UseHttpsRedirection();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapAuthEndpoints();
app.MapOrganizationEndpoints();
app.MapProjectEndpoints();
app.MapEnvironmentEndpoints();
app.MapSecretEndpoints();
app.MapServiceAccountEndpoints();
app.MapAuditEndpoints();
app.MapRoleAssignmentEndpoints();
app.MapMcpRegistryEndpoints();
app.MapSecretAccessGrantEndpoints();
app.MapCaptureLinkEndpoints();
app.MapUserEndpoints();

app.MapMcp("/mcp").RequireAuthorization();

// No frontend exists yet (ForgeVault.Web, docs/architecture/IMPLEMENTATION_READINESS.md §7) —
// without this, hitting the bare domain root returns an empty 404 that reads as "broken"
// rather than "no UI yet, API is fine." Never includes anything sensitive, same rule as
// every other unauthenticated route in this file.
app.MapGet("/", () => Results.Ok(new
{
    service = "ForgeVault",
    status = "ok",
    health = "/health/live",
    mcp = "/mcp",
    docs = "https://github.com/marcelodarckferreira/forgevault",
}));

// M0 (docs/architecture/IMPLEMENTATION_READINESS.md): liveness has no DB dependency.
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));

// M1: readiness reflects real DB connectivity. Never includes secret data
// (docs/ForgeVault.md §148 / docs/modules/10_RESILIENCE_HA_OPERATIONS.md §7).
app.MapGet("/health/ready", async (ForgeVaultDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    var dependencies = new { postgres = canConnect ? "ok" : "unreachable" };

    return canConnect
        ? Results.Ok(new { status = "ok", dependencies })
        : Results.Json(new { status = "unavailable", dependencies }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

// M16 — read-only build identity, same shape and same unauthenticated-router convention as
// ForgeHub's GET /api/v1/system/version (backend/app/api/routes/system_info.py): app
// version/git sha/build date come from env vars a build script sets (deploy/scripts/build.sh,
// mirroring ForgeHub's scripts/build.sh), never hardcoded and never guessed when absent.
app.MapGet("/api/v1/system/version", async (ForgeVaultDbContext db, IHostEnvironment hostEnv) =>
{
    var appVersion = ForgeVault.Api.VersionCatalog.ResolveAppVersion();
    var gitSha = System.Environment.GetEnvironmentVariable("FORGEVAULT_GIT_SHA") ?? "unknown";
    var buildDate = System.Environment.GetEnvironmentVariable("FORGEVAULT_BUILD_DATE") ?? "unknown";

    string? postgresVersion;
    try
    {
        postgresVersion = (await db.Database.SqlQuery<string>($"SELECT version()").ToListAsync()).FirstOrDefault();
    }
    catch
    {
        postgresVersion = null;
    }

    var bundledMigrations = db.Database.GetMigrations().ToList();
    var latestMigration = bundledMigrations.LastOrDefault();
    var changelog = ForgeVault.Api.VersionCatalog.ParseChangelog();
    var releaseDate = changelog.FirstOrDefault(r => r.Version == appVersion)?.Date ?? changelog.FirstOrDefault()?.Date;
    var runtimeVersion = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    var versionLabel = appVersion == "unknown" ? "unknown" : $"v{appVersion}";

    var components = new[]
    {
        new ForgeVault.Api.SystemComponentDto(
            "vault-api",
            "ForgeVault API & Crypto Engine",
            versionLabel,
            $"{runtimeVersion} · AES-256-GCM · /api/v1 & /mcp",
            "operational"),
        new ForgeVault.Api.SystemComponentDto(
            "vault-web",
            "Painel Administrativo (Web SPA)",
            versionLabel,
            "React · Vite · Nginx",
            "operational"),
        new ForgeVault.Api.SystemComponentDto(
            "postgres-db",
            "Banco de Dados PostgreSQL",
            postgresVersion ?? "indisponível",
            $"{bundledMigrations.Count} migrations EF Core · última: {latestMigration ?? "nenhuma"}",
            postgresVersion is not null ? "operational" : "degraded"),
    };

    return Results.Ok(new
    {
        appVersion,
        gitSha,
        gitCommitUrl = gitSha == "unknown" ? null : $"{ForgeVault.Api.VersionCatalog.GithubRepoUrl}/commit/{gitSha}",
        buildDate,
        postgresVersion,
        latestMigrationBundled = latestMigration,
        migrationsBundledCount = bundledMigrations.Count,
        githubRepoUrl = ForgeVault.Api.VersionCatalog.GithubRepoUrl,
        releaseDate,
        environment = hostEnv.EnvironmentName,
        runtimeVersion,
        components,
        changelog,
    });
}).RequireAuthorization();

app.Run();

// Exposes the top-level-statement-generated Program class to
// ForgeVault.E2E.Tests via WebApplicationFactory<Program>.
public partial class Program;
