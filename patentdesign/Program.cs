using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using patentdesign.Enums;
using patentdesign.Models;
using patentdesign.Services;
using patentdesign.Utils;
using QuestPDF.Drawing;
using QuestPDF.Infrastructure;
using Serilog;
using System.Security.Authentication;
using System.Text;
using Resend;
using Log = Serilog.Log;

// ------------------ Create Builder ------------------
var builder = WebApplication.CreateBuilder(args);

// ------------------ Load .env ONLY in Development ------------------
if (builder.Environment.IsDevelopment())
{
    var envPath = Path.Combine(Directory.GetCurrentDirectory(), ".env");
    if (File.Exists(envPath))
    {
        DotNetEnv.Env.Load(envPath);
        builder.Configuration.AddEnvironmentVariables();
        builder.Configuration.AddCommandLine(args);
    }
}
var portalBaseUrl = builder.Configuration["PORTAL_BASE_URL"]
    ?? (builder.Environment.IsDevelopment() ? "http://localhost:5173"
        : builder.Environment.IsEnvironment("Test") ? "https://test.iponigeria.com"
        : "https://portal.iponigeria.com");
if (!Uri.TryCreate(portalBaseUrl, UriKind.Absolute, out var portalUri) ||
    (portalUri.Scheme != Uri.UriSchemeHttps && portalUri.Scheme != Uri.UriSchemeHttp) ||
    (!builder.Environment.IsDevelopment() && (portalUri.Scheme != Uri.UriSchemeHttps || portalUri.IsLoopback)) ||
    !string.IsNullOrEmpty(portalUri.Query) || !string.IsNullOrEmpty(portalUri.Fragment) ||
    !string.IsNullOrEmpty(portalUri.UserInfo))
{
    throw new InvalidOperationException("PORTAL_BASE_URL must be an absolute frontend URL without credentials, query, or fragment, using non-local HTTPS outside Development.");
}
builder.Configuration["PORTAL_BASE_URL"] = portalBaseUrl.TrimEnd('/');
// ------------------ Serilog ------------------
var logPath = builder.Configuration["PatentDesignDatabase:LogPath"] ?? @"C:\IpoApiLog";

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(logPath, ".txt"),
        rollingInterval: RollingInterval.Day,
        outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

builder.Host.UseSerilog();
// ------------------ JWT Config ------------------
var jwtKey = Environment.GetEnvironmentVariable("JWT_KEY");
var jwtIssuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "https://portal.iponigeria.com";
var jwtAudience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "https://portal.iponigeria.com";

if (string.IsNullOrWhiteSpace(jwtKey))
{
    throw new Exception("JWT_KEY environment variable is missing!");
}

if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new Exception("JWT_KEY must be at least 32 bytes!");
}

builder.Configuration["Jwt:Key"] = jwtKey;
builder.Configuration["Jwt:Issuer"] = jwtIssuer;
builder.Configuration["Jwt:Audience"] = jwtAudience;

// ------------------ MongoDB Config ------------------
string? mongoConnectionString;

if (builder.Environment.IsDevelopment())
{
    mongoConnectionString = builder.Configuration["PatentDesignDatabase:ConnectionString"];
    Log.Information("Using local MongoDB connection string for development.");
}
else
{
    mongoConnectionString =
        Environment.GetEnvironmentVariable("MONGODB_CONNECTION_STRING")
        ?? builder.Configuration["PatentDesignDatabase:ConnectionStringUp"];

    // Guard against the unresolved ${...} placeholder
    if (string.IsNullOrWhiteSpace(mongoConnectionString) ||
        mongoConnectionString.StartsWith("${"))
    {
        throw new Exception("❌ MongoDB connection string is missing! Check environment variables.");
    }
}
builder.Configuration["PatentDesignDatabase:ConnectionString"] = mongoConnectionString;
builder.Configuration["PatentDesignDatabase:ConnectionStringUp"] = mongoConnectionString;
// ------------------ Redis Cache Config ------------------
var redisConnectionString = Environment.GetEnvironmentVariable("REDIS_CONNECTION_STRING")
    ?? builder.Configuration["Redis:ConnectionString"];
if (!string.IsNullOrWhiteSpace(redisConnectionString))
{
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redisConnectionString;
        options.InstanceName = "patentdesign:";
    });
    Log.Information("Redis cache configured with instance name {InstanceName}", "patentdesign:");
}
else
{
    builder.Services.AddDistributedMemoryCache();
    Log.Information("Redis connection string not found. Using in-memory cache.");
}

// ------------------ SMTP Overrides ------------------
var smtpServer = Environment.GetEnvironmentVariable("SMTP_SERVER");
var smtpUsername = Environment.GetEnvironmentVariable("SMTP_USERNAME");
var smtpPassword = Environment.GetEnvironmentVariable("SMTP_PASSWORD");

if (!string.IsNullOrWhiteSpace(smtpServer))
    builder.Configuration["EmailSettings:SmtpServer"] = smtpServer;

if (!string.IsNullOrWhiteSpace(smtpUsername))
    builder.Configuration["EmailSettings:Username"] = smtpUsername;

if (!string.IsNullOrWhiteSpace(smtpPassword))
    builder.Configuration["EmailSettings:Password"] = smtpPassword;

// ------------------ CORS ------------------
const string corsPolicy = "AllowPortal";

builder.Services.AddCors(options =>
{
    options.AddPolicy(name: corsPolicy, policy =>
    {
        policy
            .WithOrigins(
                "https://portal.iponigeria.com",
                "http://localhost:5173",
                "https://test.iponigeria.com"
            )
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

// ------------------ JWT Authentication ------------------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!)
            )
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];

                var path = context.HttpContext.Request.Path;

                if (!string.IsNullOrEmpty(accessToken) &&
                    path.StartsWithSegments("/hubs/notifications"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });

// ------------------ QuestPDF ------------------
QuestPDF.Settings.License = LicenseType.Community;
var fontPath = Path.Combine(AppContext.BaseDirectory, "assets", "Certificate.otf");
using var fontStream = File.OpenRead(fontPath);
FontManager.RegisterFont(fontStream);

// ------------------ Mongo Client (single, shared) ------------------
var mongoUrl = new MongoUrl(mongoConnectionString);
var mongoSettings = MongoClientSettings.FromUrl(mongoUrl);
if (!builder.Environment.IsDevelopment())
{
    mongoSettings.SslSettings = new SslSettings { EnabledSslProtocols = SslProtocols.Tls12 };
}

var mongoClient = new MongoClient(mongoSettings);
var mongoDatabaseName = mongoUrl.DatabaseName
    ?? builder.Configuration["PatentDesignDatabase:DatabaseName"]
    ?? throw new InvalidOperationException("Mongo database name is not configured.");
var mongoDatabase = mongoClient.GetDatabase(mongoDatabaseName);
// ---------------- RESEND (EMAILS) ----------------------
EmailServices.ValidateConfiguration(builder.Configuration);
builder.Services.AddOptions();
builder.Services.AddHttpClient<ResendClient>();
builder.Services.AddHttpClient(PaymentUtils.RemitaClientName, c => c.Timeout = TimeSpan.FromSeconds(130));
var resendApiKey = builder.Configuration["RESEND_APIKEY"]!.Trim();

builder.Services.Configure<ResendClientOptions>( o =>
{
    o.ApiToken = resendApiKey!;
} );
builder.Services.AddScoped<IResend, ResendClient>();
builder.Services.AddScoped<ResendUtils>();

// Register once; every service injects IMongoDatabase instead of building its own client.
builder.Services.AddSingleton<IMongoClient>(mongoClient);
builder.Services.AddSingleton<IMongoDatabase>(mongoDatabase);

// ------------------ Config Bindings ------------------
builder.Services.Configure<PatentDesignDBSettings>(builder.Configuration.GetSection("PatentDesignDatabase"));
builder.Services.Configure<PaymentInfo>(builder.Configuration.GetSection("PaymentInfo"));
builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection("EmailSettings"));

// ------------------ Mongo Object Serializer (round-trip object? / dynamic fields) ------------------
// Without this, properties typed as `object?` (e.g. ApplicationInfo.OldValue / NewValue) come back
// from Mongo as opaque BsonDocument/BsonValue instances that System.Text.Json serializes as `{}`,
// which is why the SuperAdmin form re-render shows blank old details.
var objectSerializer = new MongoDB.Bson.Serialization.Serializers.ObjectSerializer(type => true);
BsonSerializer.TryRegisterSerializer(typeof(object), objectSerializer);

// ------------------ Mongo Enum Serializers ------------------
BsonSerializer.RegisterSerializer(typeof(ApplicationStatuses), new EnumSerializer<ApplicationStatuses>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(FileTypes), new EnumSerializer<FileTypes>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(DesignTypes), new EnumSerializer<DesignTypes>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(PerformanceType), new EnumSerializer<PerformanceType>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(PatentApplicationTypes), new EnumSerializer<PatentApplicationTypes>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(PatentTypes), new EnumSerializer<PatentTypes>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(TicketState), new EnumSerializer<TicketState>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(FormApplicationTypes), new EnumSerializer<FormApplicationTypes>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(TradeMarkType), new EnumSerializer<TradeMarkType>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(TradeMarkLogo), new EnumSerializer<TradeMarkLogo>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(NotificationCategory), new EnumSerializer<NotificationCategory>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(NotificationAudience), new EnumSerializer<NotificationAudience>(BsonType.String));
BsonSerializer.RegisterSerializer(typeof(NotificationPriority), new EnumSerializer<NotificationPriority>(BsonType.String));

// ------------------ Controllers & Swagger ------------------
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    c.IncludeXmlComments(xmlPath, includeControllerXmlComments: true);
});
builder.Services.AddProblemDetails();

// ------------------ Services ------------------
//builder.Services.AddSingleton<ILoggerService, LoggerService>();
builder.Services.AddSignalR();
builder.Services.AddScoped<PaymentUtils>();
builder.Services.AddScoped<OppositionService>();
builder.Services.AddScoped<FilesServices>();
builder.Services.AddScoped<LettersServices>();
builder.Services.AddScoped<TicketServices>();
builder.Services.AddScoped<UsersService>();
builder.Services.AddScoped<RoleManagementService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<PostRegistrationAuditService>();
builder.Services.AddScoped<UserAccountService>();
builder.Services.AddScoped<FinanceService>();
builder.Services.AddScoped<AssignmentService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<MigrationService>();
builder.Services.AddScoped<EmailServices>();
builder.Services.AddScoped<AuthServices>();
builder.Services.AddScoped<AdminServices>();
builder.Services.AddScoped<StatisticsService>();
builder.Services.AddScoped<PublicationServices>();
builder.Services.AddScoped<NotificationServices>();

//------------------- Background Jobs ------------------
//builder.Services.AddHostedService<PublishTrademarkJob>();
builder.Services.AddHostedService<NotificationJob>();
builder.Services.AddHostedService<OppositionDeadlineService>();
builder.Services.AddHostedService<TicketAutoCloseService>();
builder.Services.AddHostedService<RoleAuditRetryService>();
builder.Services.AddHostedService<AccountTypeAuditRetryService>();

// ------------------ Build App ------------------
var app = builder.Build();

// ------------------ One-off DB backfill ------------------
//try
//{
//    using var scope = app.Services.CreateScope();
//    var oppSvc = scope.ServiceProvider.GetRequiredService<OppositionService>();
//    await oppSvc.BackfillOppositionCreatorIds();
//}
//catch (Exception ex)
//{
//    Log.Warning(ex, "Opposition backfill failed on startup \u2014 continuing");
//}

// ------------------ Pipeline ------------------
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                       | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto
});

app.UseHttpsRedirection();

app.UseCors(corsPolicy);

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
    var ex = feature?.Error;
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("GlobalExceptionHandler");
    logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, feature?.Path);

    var (status, message) = ex switch
    {
        ArgumentException or FormatException or System.Text.Json.JsonException or BadHttpRequestException
            => (StatusCodes.Status400BadRequest, ex.Message),
        KeyNotFoundException => (StatusCodes.Status404NotFound, ex.Message),
        _ => (StatusCodes.Status500InternalServerError,
            app.Environment.IsDevelopment() && ex != null ? ex.Message : "An unexpected error occurred.")
    };
    context.Response.StatusCode = status;
    context.Response.ContentType = "application/json";
    await context.Response.WriteAsJsonAsync(new { message });
}));

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();
