using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System.Text.Json.Serialization;
using Mizan.API.HealthChecks;
using Mizan.API.Middlewares;
using Mizan.API.Services;
using Mizan.Application.DTOs.Telegram;
using Mizan.Infrastructure.Services.Telegram;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Interfaces;
using Mizan.Infrastructure.Persistence;
using Mizan.Infrastructure.Persistence.Repositories;
using Mizan.Infrastructure.Services.Auth;
using Mizan.Infrastructure.Services.Email;
using Mizan.Infrastructure.Services.Push;
using Mizan.Application.DTOs.Assistant;
using Mizan.Infrastructure.Services.Gemini;

using Asp.Versioning;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Configure Serilog Structured Logging
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}"));

// Configure Form options & request limits for multipart file uploads (voice notes, attachments)
builder.Services.Configure<FormOptions>(options =>
{
    options.ValueLengthLimit = int.MaxValue;
    options.MultipartBodyLengthLimit = 52_428_800; // 50 MB
    options.MultipartHeadersLengthLimit = int.MaxValue;
    options.BufferBodyLengthLimit = 52_428_800; // 50 MB
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 52_428_800; // 50 MB
});

// 1. Controller & Validation Response Configuration
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var firstError = context.ModelState
                .Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .FirstOrDefault() ?? "بيانات الطلب غير صالحة";

            return new BadRequestObjectResult(new
            {
                statusCode = 400,
                message = firstError
            });
        };
    });

// 2. API Versioning
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = ApiVersionReader.Combine(
        new UrlSegmentApiVersionReader(),
        new HeaderApiVersionReader("x-api-version"),
        new QueryStringApiVersionReader("api-version")
    );
}).AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});

// 3. Caching
builder.Services.AddMemoryCache();

// 3. Database Context
if (!builder.Environment.IsEnvironment("Testing"))
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    builder.Services.AddDbContext<MizanDbContext>(options =>
    {
        options.UseSqlServer(connectionString);
    });
}

// 4. Dependency Injection - Core & Infrastructure Repositories
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IShopRepository, ShopRepository>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
builder.Services.AddScoped<IOtpCodeRepository, OtpCodeRepository>();
builder.Services.AddScoped<IContactRepository, ContactRepository>();
builder.Services.AddScoped<ITransactionRepository, TransactionRepository>();
builder.Services.AddScoped<IInstallmentRepository, InstallmentRepository>();
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<IInstallmentReminderLogRepository, InstallmentReminderLogRepository>();
builder.Services.AddScoped<IPeriodicReportRepository, PeriodicReportRepository>();
builder.Services.AddScoped<IDeviceTokenRepository, DeviceTokenRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();

// 5. Dependency Injection - Application Services & Email Configuration
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IContactService, ContactService>();
builder.Services.AddScoped<ITransactionService, TransactionService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IDeviceTokenService, DeviceTokenService>();
builder.Services.AddScoped<IPeriodicReportService, PeriodicReportService>();
builder.Services.AddScoped<IVoiceNoteService, VoiceNoteService>();
builder.Services.AddScoped<IInstallmentDashboardService, InstallmentDashboardService>();
builder.Services.AddScoped<IFileStorageService, Mizan.Infrastructure.Storage.LocalFileStorageService>();
#pragma warning disable CS0618 // ReportPdfGenerator marked obsolete but still registered for backward compat
        builder.Services.AddScoped<IReportPdfGenerator, Mizan.Infrastructure.Services.Reports.ReportPdfGenerator>();
#pragma warning restore CS0618
builder.Services.AddScoped<IReminderScanner, ReminderScanner>();
builder.Services.AddSingleton<IJwtProvider, JwtProvider>();
builder.Services.AddHealthChecks()
    .AddCheck<MigrationsHealthCheck>("migrations");

// Assistant & Gemini Services
builder.Services.Configure<AssistantOptions>(builder.Configuration.GetSection(AssistantOptions.SectionName));

var geminiOptions = builder.Configuration.GetSection(GeminiOptions.SectionName).Get<GeminiOptions>() ?? new GeminiOptions();
var envGeminiKey = Environment.GetEnvironmentVariable("Gemini__ApiKey") ?? Environment.GetEnvironmentVariable("Gemini:ApiKey");
if (!string.IsNullOrWhiteSpace(envGeminiKey))
{
    geminiOptions.ApiKey = envGeminiKey;
}
var envGeminiModel = Environment.GetEnvironmentVariable("Gemini__Model") ?? Environment.GetEnvironmentVariable("Gemini:Model");
if (!string.IsNullOrWhiteSpace(envGeminiModel))
{
    geminiOptions.Model = envGeminiModel;
}
var envGeminiTtsModel = Environment.GetEnvironmentVariable("Gemini__TtsModel");
if (!string.IsNullOrWhiteSpace(envGeminiTtsModel))
{
    geminiOptions.TtsModel = envGeminiTtsModel;
}

builder.Services.Configure<GeminiOptions>(options =>
{
    options.ApiKey = geminiOptions.ApiKey;
    options.Model = geminiOptions.Model;
    options.TimeoutSeconds = geminiOptions.TimeoutSeconds;
    options.MaxRetries = geminiOptions.MaxRetries;
    options.TtsModel = geminiOptions.TtsModel;
    options.TtsVoice = geminiOptions.TtsVoice;
});

builder.Services.AddHttpClient<IGeminiClient, GeminiClient>();
builder.Services.AddScoped<IAssistantSessionStore, AssistantSessionStore>();
builder.Services.AddScoped<IAssistantService, AssistantService>();

// RaaS v2: دفتر مصوّر (من غير UnitOfWork فمفيش تسجيل)، صوت سيرفر، فريق وكلاء، تيليجرام
builder.Services.Configure<SpeechOptions>(builder.Configuration.GetSection(SpeechOptions.SectionName));
builder.Services.AddScoped<ILedgerScanService, LedgerScanService>();
builder.Services.AddScoped<IAssistantSpeechService, AssistantSpeechService>();
builder.Services.AddSingleton<GeminiLiveProxy>();
builder.Services.AddScoped<ITeamService, TeamService>();

var telegramOptions = builder.Configuration.GetSection(TelegramOptions.SectionName).Get<TelegramOptions>() ?? new TelegramOptions();
// التوكن وسر الـ webhook من البيئة بس — أي قيمة في appsettings بتتجاهل عمداً
telegramOptions.BotToken = string.Empty;
telegramOptions.WebhookSecret = string.Empty;
var envTelegramToken = Environment.GetEnvironmentVariable("Telegram__BotToken");
if (!string.IsNullOrWhiteSpace(envTelegramToken))
{
    telegramOptions.BotToken = envTelegramToken;
}
var envTelegramSecret = Environment.GetEnvironmentVariable("Telegram__WebhookSecret");
if (!string.IsNullOrWhiteSpace(envTelegramSecret))
{
    telegramOptions.WebhookSecret = envTelegramSecret;
}
builder.Services.Configure<TelegramOptions>(options =>
{
    options.Enabled = telegramOptions.Enabled;
    options.BotToken = telegramOptions.BotToken;
    options.WebhookSecret = telegramOptions.WebhookSecret;
    options.LinkCodeMinutes = telegramOptions.LinkCodeMinutes;
    // يوزرنيم البوت مش سر — بييجي من appsettings أو Telegram__BotUsername
    options.BotUsername = telegramOptions.BotUsername;
    options.CustomerLinkTokenDays = telegramOptions.CustomerLinkTokenDays;
});
builder.Services.AddHttpClient<ITelegramSender, TelegramSender>();
builder.Services.AddScoped<ICustomerReminderService, CustomerReminderService>();
builder.Services.AddScoped<ITelegramService, TelegramService>();

var emailOptions = builder.Configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();
if (!builder.Environment.IsEnvironment("Testing"))
{
    if (!emailOptions.UseMockInDevelopment && string.IsNullOrWhiteSpace(emailOptions.ApiKey))
    {
        throw new InvalidOperationException(
            "FATAL CONFIGURATION ERROR: Brevo API Key must be configured via user-secrets (Email:ApiKey) or environment variable (Email__ApiKey) when UseMockInDevelopment is false.");
    }
}

builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.AddHttpClient("Brevo", (sp, client) =>
{
    var emailOpts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailOptions>>().Value;
    client.BaseAddress = new Uri("https://api.brevo.com");
    client.DefaultRequestHeaders.Add("api-key", emailOpts.ApiKey ?? string.Empty);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.Configure<EmailVerificationOptions>(builder.Configuration.GetSection(EmailVerificationOptions.SectionName));
builder.Services.AddScoped<IEmailVerificationService, DnsEmailVerificationService>();
builder.Services.Configure<Mizan.Application.DTOs.Notifications.RemindersOptions>(builder.Configuration.GetSection(Mizan.Application.DTOs.Notifications.RemindersOptions.SectionName));
builder.Services.Configure<Mizan.Application.DTOs.Reports.PeriodicReportsOptions>(builder.Configuration.GetSection(Mizan.Application.DTOs.Reports.PeriodicReportsOptions.SectionName));
builder.Services.Configure<FirebaseOptions>(builder.Configuration.GetSection(FirebaseOptions.SectionName));
var firebaseOptions = builder.Configuration.GetSection(FirebaseOptions.SectionName).Get<FirebaseOptions>() ?? new FirebaseOptions();

bool useFcmService = false;
string? activeProjectId = null;
string? pushNoOpReason = null;

if (!builder.Environment.IsEnvironment("Testing") && firebaseOptions.Enabled)
{
    if (FirebaseCredentialHelper.TryInitializeFirebase(firebaseOptions, null, out activeProjectId, out pushNoOpReason))
    {
        useFcmService = true;
        builder.Services.AddScoped<IPushNotificationService, FcmPushNotificationService>();
    }
    else
    {
        useFcmService = false;
        builder.Services.AddScoped<IPushNotificationService, NoOpPushNotificationService>();
    }
}
else
{
    pushNoOpReason = builder.Environment.IsEnvironment("Testing")
        ? "Testing environment"
        : "Firebase disabled in configuration";
    builder.Services.AddScoped<IPushNotificationService, NoOpPushNotificationService>();
}

builder.Services.AddSingleton<IUserStatusCache, Mizan.Infrastructure.Caching.UserStatusCache>();
builder.Services.AddSingleton<IPeriodicReportEmailChannel, Mizan.Infrastructure.Channels.PeriodicReportEmailChannel>();
builder.Services.AddSingleton<IReminderTriggerChannel, Mizan.Infrastructure.Channels.ReminderTriggerChannel>();
builder.Services.AddHostedService<Mizan.Infrastructure.BackgroundServices.PeriodicReportEmailWorker>();
builder.Services.AddHostedService<Mizan.Infrastructure.BackgroundServices.ReminderTriggerWorker>();
builder.Services.AddHostedService<Mizan.Infrastructure.BackgroundServices.ReminderCheckService>();
builder.Services.AddHostedService<Mizan.Infrastructure.BackgroundServices.PeriodicReportEmailRetryService>();
builder.Services.AddHostedService<Mizan.Infrastructure.BackgroundServices.AssistantSessionCleanupWorker>();

// 6. JWT Authentication & Strict Key Validation
var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();

// Explicit environment variable override — takes highest priority.
// MonsterASP sets environment variables using double-underscore notation (Jwt__SecretKey).
// builder.Configuration already handles this automatically via the standard ASP.NET Core
// environment variable configuration provider (prefix-less), but we read it explicitly
// as a safety net in case the hosting panel injects it outside the standard provider chain.
var envSecretKey = Environment.GetEnvironmentVariable("Jwt__SecretKey");
if (!string.IsNullOrWhiteSpace(envSecretKey))
{
    jwtOptions.SecretKey = envSecretKey;
}

// Keys that must never be used in production (leaked / default keys from source control)
var rejectedKeys = new HashSet<string>(StringComparer.Ordinal)
{
    "MizanSecretSuperKeyForJwtSigning_MustBeAtLeast32BytesLong_2026!",
    "Mizan2026SuperSecretKeyForJwtTokenGeneration!@#"
};

if (!builder.Environment.IsEnvironment("Testing"))
{
    if (string.IsNullOrWhiteSpace(jwtOptions.SecretKey) ||
        Encoding.UTF8.GetByteCount(jwtOptions.SecretKey) < 32 ||
        rejectedKeys.Contains(jwtOptions.SecretKey))
    {
        throw new InvalidOperationException(
            "FATAL SECURITY ERROR: A secure JWT secret key (minimum 32 bytes) must be configured via user-secrets or environment variables. " +
            "The leaked default key and empty keys are strictly rejected.");
    }
}
else
{
    if (string.IsNullOrWhiteSpace(jwtOptions.SecretKey) || Encoding.UTF8.GetByteCount(jwtOptions.SecretKey) < 32)
    {
        jwtOptions.SecretKey = "TestEnvironmentSecretKey_MustBeAtLeast32BytesLong_ForTestingOnly!";
    }
}

builder.Services.Configure<JwtOptions>(options =>
{
    options.SecretKey = jwtOptions.SecretKey;
    options.Issuer = jwtOptions.Issuer;
    options.Audience = jwtOptions.Audience;
    options.AccessTokenExpirationMinutes = jwtOptions.AccessTokenExpirationMinutes;
    options.RefreshTokenExpirationDays = jwtOptions.RefreshTokenExpirationDays;
});

var key = Encoding.UTF8.GetBytes(jwtOptions.SecretKey);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing");
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ValidateIssuer = true,
        ValidIssuer = jwtOptions.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtOptions.Audience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };
});

builder.Services.AddAuthorization();

// 7. Rate Limiting — partitioned by IP (H3: each client gets its own bucket)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Auth endpoints: strict — 10 requests/minute per IP
    options.AddPolicy<string>("AuthPolicy", context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var limit = builder.Environment.IsEnvironment("Testing") ? 1000 : 10;
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });

    // General endpoints: 100 requests/minute per IP
    options.AddPolicy<string>("GeneralPolicy", context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var limit = builder.Environment.IsEnvironment("Testing") ? 2000 : 100;
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });

    // Assistant endpoints: 20 requests/minute per user
    options.AddPolicy<string>("AssistantPolicy", context =>
    {
        var partitionKey = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? context.Connection.RemoteIpAddress?.ToString()
            ?? "unknown";
        var limit = builder.Environment.IsEnvironment("Testing") ? 2000 : 20;
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });
});

// 8. CORS Policies (Permissive in Dev, Restricted in Production)
builder.Services.AddCors(options =>
{
    options.AddPolicy("DevelopmentCors", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod();
    });

    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
    options.AddPolicy("ProductionCors", policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
    });
});

// 9. Swagger / OpenAPI with JWT Bearer Documentation
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Mizan API — ميزان",
        Version = "v1",
        Description = "API توثيق وإدارة الديون والمبيعات والأقساط لتطبيق ميزان"
    });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "أدخل رمز JWT token بهذا الشكل: Bearer {your token}"
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// Migrations: بره Testing لازم الحالة تكون واضحة — يا تتطبق يا الإقلاع يفشل بصوت عالي.
// (درس النسخة القديمة: سيرفر شغال بـ schema قديمة وكل الشاشات بتقع في صمت.)
if (!app.Environment.IsEnvironment("Testing"))
{
    var runMigrations = app.Configuration.GetValue<bool>("RUN_MIGRATIONS", app.Environment.IsDevelopment());
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<MizanDbContext>();

    try
    {
        var pendingMigrations = dbContext.Database.GetPendingMigrations().ToList();
        if (pendingMigrations.Count == 0)
        {
            app.Logger.LogInformation("Database migrations: up to date.");
        }
        else if (runMigrations)
        {
            app.Logger.LogWarning(
                "Database migrations: applying {Count} pending migration(s): {Migrations}",
                pendingMigrations.Count, string.Join(", ", pendingMigrations));
            dbContext.Database.Migrate();
            app.Logger.LogInformation("Database migrations: applied successfully.");
        }
        else
        {
            app.Logger.LogError(
                "Database migrations: {Count} pending migration(s) NOT applied (RUN_MIGRATIONS is off): {Migrations}",
                pendingMigrations.Count, string.Join(", ", pendingMigrations));
            throw new InvalidOperationException(
                $"FATAL: {pendingMigrations.Count} pending database migration(s) not applied: " +
                $"{string.Join(", ", pendingMigrations)}. " +
                "Set RUN_MIGRATIONS=true or apply migrations manually before starting.");
        }
    }
    catch (InvalidOperationException)
    {
        throw;
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Database migrations check failed at startup.");
        throw new InvalidOperationException(
            "FATAL: could not verify/apply database migrations at startup. See logs for details.", ex);
    }
}

if (useFcmService)
{
    app.Logger.LogInformation("Push: FCM enabled ({ProjectId})", activeProjectId ?? "default");
}
else
{
    app.Logger.LogInformation("Push: NoOp ({Reason})", pushNoOpReason ?? "disabled");
}

// 10. Middleware Pipeline
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseSerilogRequestLogging();

if (!app.Environment.IsEnvironment("Testing") && !app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Mizan API v1");
        c.RoutePrefix = "swagger";
    });
}

app.UseCors(app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing") ? "DevelopmentCors" : "ProductionCors");
app.UseStaticFiles();
app.UseWebSockets();
app.UseRateLimiter();

app.UseAuthentication();
app.UseMiddleware<AccountStatusMiddleware>();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

public partial class Program { }
