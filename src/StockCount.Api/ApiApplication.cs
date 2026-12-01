using System.Net;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Cryptography;
using System.Text;
using StockCount.Contracts;
using StockCount.Core;
using StockCount.Infrastructure;

namespace StockCount.Api;

/// <summary>
/// Share the exact same API routes between standalone CLI and the Tauri 2 C# Sidecar.
/// The host supplies SQL settings, Kestrel listeners and a SQLite logging provider.
/// </summary>
public static class ApiApplication
{
    public static WebApplication Build(
        string[] args,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configureBuilder?.Invoke(builder);
        builder.Services.AddProblemDetails();
        builder.Services.AddSingleton(services =>
        {
            var config = services.GetRequiredService<IConfiguration>();
            return new LocationValidationOptions(
                config.GetValue<bool>("StockCount:Location:TestCheckSite"),
                config.GetValue<bool>("StockCount:Location:TestCheckWarehouse"),
                config.GetValue<bool>("StockCount:Location:ProductionCheckSite"),
                config.GetValue<bool>("StockCount:Location:ProductionCheckWarehouse"));
        });
        builder.Services.AddStockCountDocumentation();
        builder.Services.AddScoped<IInventoryReadRepository>(services =>
        {
            var config = services.GetRequiredService<IConfiguration>();
            return new SqlInventoryReadRepository(
                config.GetConnectionString("SageX3") ?? "",
                config.GetValue<bool>("StockCount:EnableTestWrites"),
                config.GetValue<bool>("StockCount:EnableProductionWrites"),
                config.GetValue<bool>("StockCount:Write:TestSchemaReviewed"),
                config.GetValue<bool>("StockCount:Write:ProductionSchemaReviewed"),
                 services.GetRequiredService<LocationValidationOptions>());
        });
        builder.Services.TryAddScoped<IInventoryHistoryRepository>(services =>
            (IInventoryHistoryRepository)services.GetRequiredService<IInventoryReadRepository>());
        builder.Services.AddScoped<IInventoryWriteRepository>(services =>
        {
            var config = services.GetRequiredService<IConfiguration>();
            var options = new CountWriteOptions(
                config.GetValue<bool>("StockCount:EnableTestWrites"),
                config.GetValue<bool>("StockCount:EnableProductionWrites"),
                config["StockCount:Write:AuditUser"] ?? "",
                config.GetValue<bool>("StockCount:Write:TestSchemaReviewed"),
                config.GetValue<bool>("StockCount:Write:ProductionSchemaReviewed"),
                 services.GetRequiredService<LocationValidationOptions>(),
                config.GetValue<bool>("StockCount:Write:TestQuantityUpdatesReviewed", true),
                config.GetValue<bool>("StockCount:Write:ProductionQuantityUpdatesReviewed", true));
            return new SqlInventoryWriteRepository(config.GetConnectionString("SageX3") ?? "", options);
        });
        
        builder.Services.TryAddScoped<IInventoryCorrectionRepository>(services =>
            (IInventoryCorrectionRepository)services.GetRequiredService<IInventoryWriteRepository>());
        var app = builder.Build();
        var locationRules = app.Services.GetRequiredService<LocationValidationOptions>();
        app.Logger.LogInformation("盘点库位校验规则：XTEST 站点 {TestSite} / 仓库 {TestWarehouse}，COB 站点 {ProductionSite} / 仓库 {ProductionWarehouse}",
            locationRules.TestCheckSite, locationRules.TestCheckWarehouse,
            locationRules.ProductionCheckSite, locationRules.ProductionCheckWarehouse);
        // Capture outside exception handling so the log includes the actual problem response.
        app.UseMiddleware<StockCount.Api.Logging.ApiExchangeLogging>();
        app.UseExceptionHandler();
        app.UseStockCountDocumentation();

        // Persist structured HTTP access records through the configured ILogger provider.
        // Detailed business JSON is captured by ApiExchangeLogging; credentials and unknown fields are excluded.
        app.Use(async (context, next) =>
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var path = context.Request.Path;
            var health = path.Equals(new PathString("/health"));
            var ready = path.Equals(new PathString("/ready"));
            var remote = context.Connection.RemoteIpAddress;
            if (remote?.IsIPv4MappedToIPv6 == true) remote = remote.MapToIPv4();
            var loopback = remote is not null && IPAddress.IsLoopback(remote);
            var marked = context.Request.Headers["X-StockCount-Connection-Test"].ToString() == "1";
            var diagnostic = (health || ready) && (marked || !loopback);
            var probeId = Guid.TryParse(context.Request.Headers["X-StockCount-Diagnostic-Id"].ToString(), out var id)
                ? id.ToString("D") : "-";
            var environment = context.Request.Headers["X-StockCount-Environment"].ToString() switch
            {
                "Test" => "XTEST", "Production" => "COB", _ => "未指定"
            };
            var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();
            var diagnosticLogger = loggerFactory.CreateLogger("StockCount.Api.Connection");
            if (diagnostic)
                diagnosticLogger.LogInformation(
                    "PDA 连接请求：来源 {RemoteIp}，本机端口 {Port}，检查 {Check}，帐套 {Environment}，诊断编号 {DiagnosticId}",
                    remote?.ToString() ?? "未知", context.Connection.LocalPort,
                    health ? "API 健康" : "数据库就绪", environment, probeId);
            var failed = false;
            try { await next(); }
            catch { failed = true; throw; }
            finally
            {
                started.Stop();
                if (diagnostic)
                {
                    var status = failed ? 500 : context.Response.StatusCode;
                    var result = status switch
                    {
                        200 => health ? "API 可达" : "数据库连接成功",
                        401 => "设备密钥未授权",
                        403 => "访问被拒绝",
                        503 => "数据库未就绪",
                        _ => "检查失败"
                    };
                    diagnosticLogger.Log(status == 200 ? LogLevel.Information : LogLevel.Warning,
                        "PDA 连接结果：来源 {RemoteIp}，{Result}，HTTP {StatusCode}，耗时 {DurationMs} ms，诊断编号 {DiagnosticId}",
                        remote?.ToString() ?? "未知", result, status, started.ElapsedMilliseconds, probeId);
                }
                else if (!health && !path.StartsWithSegments("/api/v1"))
                {
                    var logger = loggerFactory.CreateLogger("StockCount.Api.Http");
                    logger.LogInformation("HTTP {Method} {Path} -> {StatusCode} ({DurationMs} ms)",
                        context.Request.Method, context.Request.Path.Value,
                        failed ? 500 : context.Response.StatusCode, started.ElapsedMilliseconds);
                }
            }
        });

        // Keyed legacy mode remains supported. With explicit keyless LAN mode,
        // only direct private IPv4/loopback peers may access business endpoints.
        var deviceKey = app.Configuration["StockCount:DeviceKey"];
        var allowKeylessLan = app.Configuration.GetValue<bool>("StockCount:AllowKeylessLan");
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            var guarded = path.StartsWithSegments("/api/v1") || path.StartsWithSegments("/ready");
            if (guarded)
            {
                if (string.IsNullOrEmpty(deviceKey))
                {
                    var remote = context.Connection.RemoteIpAddress;
                    var isLocal = remote is not null
                        && (IPAddress.IsLoopback(remote)
                            || (remote.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(remote.MapToIPv4())));
                    if (!isLocal && !(allowKeylessLan && ApiEndpointPolicy.IsPrivateLanAddress(remote)))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await context.Response.WriteAsJsonAsync(new { code = "DEVICE_ACCESS_NOT_CONFIGURED" });
                        return;
                    }
                }
                else
                {
                    var supplied = context.Request.Headers["X-StockCount-Device-Key"].ToString();
                    var inputBytes = Encoding.UTF8.GetBytes(supplied);
                    var expectedBytes = Encoding.UTF8.GetBytes(deviceKey);
                    if (supplied.Length > 256 || !CryptographicOperations.FixedTimeEquals(inputBytes, expectedBytes))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        await context.Response.WriteAsJsonAsync(new { code = "DEVICE_NOT_AUTHORIZED" });
                        return;
                    }
                }
            }
            await next();
        });
        
        
        // Desktop-only graceful shutdown. Requires a per-process random secret
        // AND an actual loopback peer; no public API route can trigger this.
        app.MapPost("/internal/shutdown", (HttpContext context,
            IHostApplicationLifetime lifetime) =>
        {
            var token = app.Configuration["StockCount:AdminToken"];
            var supplied = context.Request.Headers["X-StockCount-Admin"].ToString();
            var address = context.Connection.RemoteIpAddress;
            var loopback = address is not null &&
                (IPAddress.IsLoopback(address) ||
                 (address.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(address.MapToIPv4())));
            if (!loopback || string.IsNullOrWhiteSpace(token) ||
                supplied.Length > 256 ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(supplied),
                    Encoding.UTF8.GetBytes(token)))
                return Results.NotFound();

            context.Response.OnCompleted(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });
            return Results.Accepted();
        }).ExcludeFromDescription();

        // Liveness only: does not imply that SQL Server is reachable.
        app.MapGet("/health", () => Results.Ok(new
        {
            service = "StockCount.Api",
            status = "Running",
            version = "0.2.0-transactional",
            utc = DateTimeOffset.UtcNow
        }));
        
        app.MapGet("/ready", async (HttpContext context, IInventoryReadRepository repository,
            ILogger<Program> logger, CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            try
            {
                await repository.PingAsync(cancellationToken);
                return Results.Ok(new { environment = environment.Name, database = "Reachable" });
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Database readiness failed for {Environment}", environment.Name);
                return Error(503, "DATABASE_UNAVAILABLE", "数据库暂时不可访问或尚未配置。", environment.Name);
            }
        });
        
        app.MapGet("/api/v1/inventory-counts",
            async (HttpContext context, IInventoryReadRepository repository, int? pageSize,
                string? cursor, string? search, CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            if (!TryPage(pageSize, cursor, out var size, out var skip))
                return Error(400, "PAGINATION_INVALID", "pageSize 必须在 1..100，cursor 必须是有效偏移量。", environment.Name);
            if (search?.Length > 100)
                return Error(400, "SEARCH_TOO_LONG", "搜索文本不能超过 100 个字符。", environment.Name);
        
            var rows = await repository.GetCountsAsync(environment, skip, size + 1,
                string.IsNullOrWhiteSpace(search) ? null : search.Trim(), cancellationToken);
            var next = rows.Count > size ? (skip + size).ToString() : null;
            return Results.Ok(new CountPage(environment.Name, rows.Take(size).ToArray(), next));
        });
        
        app.MapGet("/api/v1/inventory-counts/{countNumber}",
            async (HttpContext context, string countNumber, IInventoryReadRepository repository,
                CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            if (string.IsNullOrWhiteSpace(countNumber) || countNumber.Length > 30)
                return Error(400, "COUNT_NUMBER_INVALID", "盘点单号不合法。", environment.Name);
            var count = await repository.GetCountAsync(environment, countNumber, cancellationToken);
            return count is null
                ? Error(404, "COUNT_NOT_FOUND", "未找到对应盘点单。", environment.Name)
                : Results.Ok(new CountDetails(environment.Name, count));
        });
        
        app.MapPost("/api/v1/locations/resolve",
            async (HttpContext context, ResolveLocationRequest request, IInventoryReadRepository repository,
                ILogger<Program> logger, LocationValidationOptions validationOptions, CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            if (string.IsNullOrWhiteSpace(request.CountNumber) || request.CountNumber.Length > 30 ||
                request.CountNumber.Any(char.IsControl))
                return Error(400, "LOCATION_REQUEST_INVALID", "盘点单号无效，请重新选择盘点单。", environment.Name);

            if (!LocationScanPolicy.TryParse(request.RawCode, out var locationCode))
                return Error(422, "LOCATION_FORMAT_INVALID",
                    LocationScanPolicy.Describe("LOCATION_FORMAT_INVALID"), environment.Name);

            try
            {
                var count = await repository.GetCountAsync(environment, request.CountNumber, cancellationToken);
                if (count is null)
                    return Error(404, "COUNT_NOT_FOUND", LocationScanPolicy.Describe("COUNT_NOT_FOUND"), environment.Name);
                var matches = await repository.InspectLocationAsync(environment, count.SiteCode,
                    count.WarehouseCode, locationCode, cancellationToken);
                var scope = validationOptions.For(environment.Name);
                var code = scope.Classify(matches.TotalMatches, matches.ScopedMatches);
                if (code is not null)
                {
                    logger.LogInformation("库位校验未通过：帐套 {Environment}，原因 {Code}", environment.Name, code);
                    return Error(code == "LOCATION_NOT_FOUND" ? 404 : code == "LOCATION_AMBIGUOUS" ? 409 : 422,
                        code, scope.Describe(code), environment.Name);
                }
                return Results.Ok(new ResolvedLocation(environment.Name, matches.LocationCode!,
                    count.SiteCode, count.WarehouseCode, true, null));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                logger.LogWarning(error, "库位查询失败：帐套 {Environment}", environment.Name);
                return Error(503, "LOCATION_LOOKUP_UNAVAILABLE",
                    LocationScanPolicy.Describe("LOCATION_LOOKUP_UNAVAILABLE"), environment.Name);
            }
        });

        app.MapPost("/api/v1/labels/resolve",
            async (HttpContext context, ResolveLabelRequest request, IInventoryReadRepository repository,
                CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            if (string.IsNullOrWhiteSpace(request.CountNumber) || request.CountNumber.Length > 30 ||
                string.IsNullOrWhiteSpace(request.RawQrCode) || request.RawQrCode.Length > 200)
                return Error(400, "BARCODE_UNSUPPORTED", "请输入盘点单号与完整标签二维码。", environment.Name);
            var count = await repository.GetCountAsync(environment, request.CountNumber, cancellationToken);
            if (count is null) return Error(404, "COUNT_NOT_FOUND", "未找到对应盘点单。", environment.Name);
        
            // Exact QR first; only a definitive miss allows a structured ID fallback.
            // IMPORTANT: STA_0 must not be used as an admission filter.
            LabelRecord? label;
            try
            {
                label = await repository.FindLabelAsync(environment, request.CountNumber,
                    request.RawQrCode.TrimEnd('\r','\n'), cancellationToken);
            }
            catch (CountWriteException error) when (error.Code == "LABEL_AMBIGUOUS")
            {
                return Error(error.StatusCode, error.Code, error.Message, environment.Name);
            }
            if (label is null)
                return Error(404, "LABEL_NOT_FOUND", "完整二维码及箱号均未查询到标签。", environment.Name);
        
            var resolved = new ResolvedLabel(
                environment.Name, label.BoxNumber, label.ItemCode, label.ItemName,
                label.Specification, label.LotNumber, label.StockUnit,
                label.LabelQty, label.LabelStatusCode, label.AlreadyRecordedInCount);
            if (request.LocationCode is not null)
            {
                if (string.IsNullOrWhiteSpace(request.LocationCode) || request.LocationCode.Length > 10 ||
                    request.LocationCode.Any(char.IsControl))
                    return Error(400,"LOCATION_REQUEST_INVALID","盘点库位无效。",environment.Name);
                var correction = context.RequestServices.GetRequiredService<IInventoryCorrectionRepository>();
                var decision = await correction.InspectCorrectionAsync(environment,request.CountNumber,
                    request.LocationCode,label.BoxNumber,label.ItemCode,label.LotNumber,label.StockUnit,cancellationToken);
                resolved = resolved with { Decision=decision, AlreadyRecordedInCount=decision.Mode != "New" };
            }
            return Results.Ok(resolved);
        });
        
        app.MapGet("/api/v1/inventory-counts/{countNumber}/items",
            async (HttpContext context, string countNumber, IInventoryReadRepository repository,
                int? pageSize, string? cursor, CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            if (string.IsNullOrWhiteSpace(countNumber) || countNumber.Length > 30)
                return Error(400, "COUNT_NUMBER_INVALID", "盘点单号不合法。", environment.Name);
            if (!TryPage(pageSize, cursor, out var size, out var skip))
                return Error(400, "PAGINATION_INVALID", "分页参数不合法。", environment.Name);
            if (await repository.GetCountAsync(environment, countNumber, cancellationToken) is null)
                return Error(404, "COUNT_NOT_FOUND", "未找到对应盘点单。", environment.Name);
            var rows = await repository.GetItemsAsync(environment, countNumber, skip, size + 1, cancellationToken);
            var next = rows.Count > size ? (skip + size).ToString() : null;
            return Results.Ok(new CountItemPage(environment.Name, rows.Take(size).ToArray(), next));
        });
        
        // Separate read endpoint: older APKs continue to use offset pagination unchanged.
        app.MapGet("/api/v1/inventory-counts/{countNumber}/history",
            async (HttpContext context, string countNumber, IInventoryHistoryRepository repository,
                int? pageSize, string? cursor, string? boxSearch, string? location,
                CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            var size = pageSize ?? HistoryPagingPolicy.PageSize;
            if (!HistoryQuery.TryCreate(environment.Name, countNumber, boxSearch, location, out var query) ||
                !HistoryPagingPolicy.ValidSize(size) || !HistoryCursor.TryDecode(cursor, query, out var position))
                return Error(400, "HISTORY_QUERY_INVALID", "箱码搜索最多20字符，库位最多10字符；分页游标须对应当前筛选。", environment.Name);
            var page = await repository.GetHistoryAsync(environment, query, position, size, cancellationToken);
            return page is null
                ? Error(404, "COUNT_NOT_FOUND", "未找到对应盘点单。", environment.Name)
                : Results.Ok(page);
        });

        // Idempotent, transactional write. Actual mutation requires explicit
        // server-side environment + schema-approval flags; no auxiliary table.
        app.MapPost("/api/v1/inventory-counts/{countNumber}/items",
            async (HttpContext context, string countNumber, SaveCountItemRequest request,
                IInventoryWriteRepository repository, ILogger<SqlInventoryWriteRepository> logger,
                CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            var keyHeader = context.Request.Headers["Idempotency-Key"].ToString();
            if (!Guid.TryParse(keyHeader, out var requestId) || requestId == Guid.Empty)
                return Error(400, "IDEMPOTENCY_KEY_REQUIRED",
                    "Idempotency-Key 必须为非空 UUID；同一笔请求重试要复用原 UUID。", environment.Name);
            try
            {
                var saved = await repository.SubmitAsync(
                    environment, countNumber, requestId, request, cancellationToken);
                var location = $"/api/v1/submissions/{requestId}?countNumber={Uri.EscapeDataString(countNumber)}";
                return saved.Replayed
                    ? Results.Ok(saved)
                    : Results.Created(location, saved);
            }
            catch (CountWriteException error)
            {
                logger.LogWarning(error, "Count submit rejected: {Code}, {Environment}, {RequestId}, {Reason}",
                    error.Code, environment.Name, requestId, error.Message);
                return Error(error.StatusCode, error.Code, error.Message, environment.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Error(503, "SUBMISSION_OUTCOME_UNKNOWN",
                    "请求已取消，提交结果可能不确定。请使用原 Idempotency-Key 查询结果，勿换新请求ID。", environment.Name);
            }
            catch (Exception error)
            {
                logger.LogError(error, "Count submission uncertain: {Environment}, {RequestId}",
                    environment.Name, requestId);
                return Error(503, "SUBMISSION_OUTCOME_UNKNOWN",
                    "提交状态未知，请使用原请求ID查询结果，切勿生成新请求重试。", environment.Name);
            }
        });

        app.MapPatch("/api/v1/inventory-counts/{countNumber}/items/{detailId}",
            async (HttpContext context, string countNumber, string detailId, UpdateCountItemRequest request,
                IInventoryCorrectionRepository repository, ILogger<SqlInventoryWriteRepository> logger,
                CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context,out var environment)) return BadEnvironment();
            if (!Guid.TryParse(context.Request.Headers["Idempotency-Key"].ToString(),out var requestId) ||
                requestId == Guid.Empty)
                return Error(400,"IDEMPOTENCY_KEY_REQUIRED","更新必须保留非空请求 UUID。",environment.Name);
            try
            {
                return Results.Ok(await repository.UpdateQuantityAsync(environment,countNumber,detailId,
                    requestId,request,cancellationToken));
            }
            catch (CountWriteException error)
            {
                if (error.Code == "UPDATE_POSTCHECK_FAILED")
                    logger.LogWarning(error,"Count correction postcheck rejected (rolled back): {Code}, {Environment}, {RequestId}, {Mismatch}",
                        error.Code,environment.Name,requestId,error.InnerException?.Message);
                else
                    logger.LogWarning("Count correction rejected: {Code}, {Environment}, {RequestId}",error.Code,environment.Name,requestId);
                return Error(error.StatusCode,error.Code,error.Message,environment.Name);
            }
            catch (Exception error)
            {
                logger.LogWarning(error,"Count correction uncertain: {Environment}, {RequestId}",environment.Name,requestId);
                return Error(503,"SUBMISSION_OUTCOME_UNKNOWN","更新结果待确认，请使用原 UUID 查询。",environment.Name);
            }
        });

        app.MapGet("/api/v1/submissions/{requestId:guid}",
            async (HttpContext context, Guid requestId, string? countNumber,
                IInventoryWriteRepository repository, ILogger<SqlInventoryWriteRepository> logger,
                CancellationToken cancellationToken) =>
        {
            if (!TryEnvironment(context, out var environment)) return BadEnvironment();
            if (string.IsNullOrWhiteSpace(countNumber) || countNumber.Length > 30)
                return Error(400, "COUNT_NUMBER_INVALID",
                    "查询提交结果必须指定盘点单号 ?countNumber=。", environment.Name);
            try
            {
                var stored = await repository.GetSubmissionAsync(
                    environment, countNumber, requestId, cancellationToken);
                return stored is null
                    ? Error(404, "SUBMISSION_NOT_FOUND",
                        "未找到该请求的已提交记录；如之前发生网络超时，请以原 UUID 安全重试。", environment.Name)
                    : Results.Ok(stored);
            }
            catch (CountWriteException error)
            {
                return Error(error.StatusCode, error.Code, error.Message, environment.Name);
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Submission lookup failed: {Environment}, {RequestId}",
                    environment.Name, requestId);
                return Error(503, "SUBMISSION_LOOKUP_UNAVAILABLE",
                    "盘点明细暂时不可查询，不能据此断言 ERP 未写入。", environment.Name);
            }
        });
        
        return app;
    }

    static bool TryEnvironment(HttpContext context, out SelectedEnvironment environment) =>
        EnvironmentSelector.TryResolve(
            context.Request.Headers["X-StockCount-Environment"].ToString(), out environment);
    
    static bool TryPage(int? pageSize, string? cursor, out int size, out int skip)
    {
        size = pageSize ?? 50;
        skip = 0;
        return size is >= 1 and <= 100
            && (string.IsNullOrEmpty(cursor) || (int.TryParse(cursor, out skip) && skip >= 0))
            && skip <= 1_000_000;
    }
    
    static IResult BadEnvironment() =>
        Error(400, "ENVIRONMENT_INVALID",
            "必须在 X-StockCount-Environment 请求头中指定 Test 或 Production。");
    
    static IResult Error(int status, string code, string title, string? environment = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (environment is not null) extensions["environment"] = environment;
        return Results.Problem(statusCode: status, title: title, extensions: extensions);
    }
}
