using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace AkashicRecords.Hub;

/// <summary>Builds the hub. Kept apart from Program.cs so the smoke test can host it in-process
/// on a real Kestrel port with a throw-away data folder.</summary>
public static class HubApp
{
    public const string DeviceItem = "hub.device";
    public const int DefaultPullLimit = 500;
    public const int MaxPullLimit = 1000;
    public const int MaxBatch = 1000;

    public static string Version =>
        typeof(HubApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    public static WebApplication Build(string[] args, HubOptions? options = null, IThreeDModelConverter? threeDModelConverter = null)
    {
        options = (options ?? HubOptions.Load(args)).Normalize();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory, // a service starts in System32: never rely on the working directory
        });
        builder.Services.AddWindowsService(o => o.ServiceName = "AkashicHub"); // no effect outside a Windows service
        builder.WebHost.UseUrls(options.EffectiveUrl);
        // The framework's own request lines (paths, queries) stay out of the service log: the hub writes its own
        // (RequestLog), which knows which paths to shorten. Warnings and errors still show.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.PropertyNameCaseInsensitive = true;
        });

        Directory.CreateDirectory(options.DataDir);
        var store = new HubStore(options.DatabasePath);
        var blobs = new BlobStore(options.BlobDir);
        var log = new RequestLog(options.LogDir);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(blobs);
        builder.Services.AddSingleton(log);
        var cache = new ComputeCache(options);
        builder.Services.AddSingleton(cache);
        var board = new DownloadStore(options.DownloadsDbPath);
        builder.Services.AddSingleton(board);
        if (options.Downloads) builder.Services.AddHostedService<DownloadWorker>();
        var computeJobs = new ComputeStore(options.ComputeDbPath);
        var computeCatalog = new ComputeCatalog(options);
        var computeWorkers = new ComputeWorkers();
        builder.Services.AddSingleton(computeJobs);
        builder.Services.AddSingleton(computeCatalog);
        builder.Services.AddSingleton(computeWorkers);
        builder.Services.AddSingleton<ComputeAttach>();
        if (options.Compute) builder.Services.AddHostedService<HubComputeWorker>();
        builder.Services.AddHostedService<BlobCleaner>(); // files nothing uses any more: removed after DeleteAfterDays
        builder.Services.AddHostedService<MailWorker>(); // bookings by mail into the calendar, once a mailbox is set (hub mail)

        var app = builder.Build();
        var lastTouch = new ConcurrentDictionary<string, long>();

        // Request log + authentication. Only /health and /auth/pair are open; everything else
        // needs the token of a paired, non-revoked device.
        app.Use(async (ctx, next) =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var path = ctx.Request.Path.Value ?? "";
                var open = path.Equals("/health", StringComparison.OrdinalIgnoreCase)
                           || path.Equals("/auth/pair", StringComparison.OrdinalIgnoreCase);
                if (!open)
                {
                    var header = ctx.Request.Headers.Authorization.ToString();
                    var device = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                        ? store.Authenticate(header["Bearer ".Length..].Trim())
                        : null;
                    if (device is null)
                    {
                        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        ctx.Response.Headers.WWWAuthenticate = "Bearer";
                        await ctx.Response.WriteAsJsonAsync(new { error = "unauthorized" });
                        return;
                    }
                    ctx.Items[DeviceItem] = device;
                    var minute = Environment.TickCount64 / 60_000;
                    if (lastTouch.TryGetValue(device, out var seen) ? seen != minute : true)
                    {
                        lastTouch[device] = minute;
                        store.Touch(device, ctx.Request.Headers[HubStore.BuildHeader].FirstOrDefault()?.Trim() is { Length: > 0 } b ? b : null);
                    }
                }
                await next(ctx);
            }
            finally
            {
                log.Write(ctx, sw.ElapsedMilliseconds);
            }
        });

        app.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            version = Version,
            head_seq = store.HeadSeq(),
            journal_id = store.JournalId(), // HubStore.Journal.cs: renewed by every restore
        }));

        app.MapPost("/auth/pair", (PairRequest? req) =>
        {
            if (req is null || string.IsNullOrWhiteSpace(req.Code)) return Results.BadRequest(new { error = "code required" });
            var deviceId = string.IsNullOrWhiteSpace(req.DeviceId) ? Guid.NewGuid().ToString() : req.DeviceId.Trim();
            if (deviceId.Length > 64 || deviceId.Any(char.IsControl)) return Results.BadRequest(new { error = "device_id invalid" });
            var name = string.IsNullOrWhiteSpace(req.DeviceName) ? deviceId : req.DeviceName.Trim();
            if (name.Length > 100) name = name[..100];

            var token = store.Pair(req.Code.Trim(), deviceId, name);
            if (token is null)
            {
                log.Info($"pair refused for device '{deviceId}'");
                return Results.Json(new { error = "invalid_code" }, statusCode: StatusCodes.Status403Forbidden);
            }
            log.Info($"paired device '{deviceId}' ({name})");
            return Results.Ok(new PairResponse(deviceId, token));
        });

        // The paired devices' names, so a device can say who wrote what (« version du téléphone ») instead of an id.
        app.MapGet("/devices", () => Results.Ok(new
        {
            devices = store.Devices().Where(d => !d.Revoked).Select(d => new { device_id = d.DeviceId, name = d.Name }),
        }));

        // « Nom de cet appareil »: the calling device renames itself.
        app.MapPut("/devices/me", (DeviceNameRequest? req, HttpContext ctx) =>
        {
            var name = req?.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Any(char.IsControl)) return Results.BadRequest(new { error = "name required" });
            if (name.Length > 100) name = name[..100];
            store.Rename((string)ctx.Items[DeviceItem]!, name);
            return Results.Ok(new { name });
        });

        // « Retirer » in the apps' server screen: an old pairing left behind (a phone reinstalled or given away). Its token
        // stops working, as with the `revoke` command; its rows and settings stay. Never the calling device itself, never
        // the hub: a device cannot cut itself off by mistake.
        app.MapPost("/devices/{id}/revoke", (string id, HttpContext ctx) =>
        {
            var caller = (string)ctx.Items[DeviceItem]!;
            if (id == caller) return Results.BadRequest(new { error = "a device cannot remove itself" });
            if (id == HubStore.HubDevice) return Results.BadRequest(new { error = "the hub cannot be removed" });
            if (!store.Revoke(id)) return Results.NotFound(new { error = "no such device" });
            log.Info($"device '{id}' removed by '{caller}'");
            return Results.Ok(new { revoked = id });
        });

        // A device's own settings (GUIDE-REPRISE risk 10): saved after each change, taken back by a reinstalled device of
        // the same kind (« Reprendre les réglages de… »). Never merged between devices.
        app.MapPut("/devices/me/settings", (DeviceSettingsRequest? req, HttpContext ctx) =>
        {
            if (req is null || !HubStore.IsSettingsKind(req.Kind)) return Results.BadRequest(new { error = "kind must be pc or phone" });
            if (req.Settings is not { ValueKind: JsonValueKind.Object } settings) return Results.BadRequest(new { error = "settings must be an object" });
            var json = settings.GetRawText();
            if (json.Length > HubStore.MaxSettingsBytes) return Results.BadRequest(new { error = "settings too large" });
            store.SaveSettings((string)ctx.Items[DeviceItem]!, req.Kind!, json);
            return Results.Ok(new { saved = true });
        });

        // Whose settings are kept, without their content: the list « Reprendre les réglages de… » offers.
        app.MapGet("/devices/settings", (string? kind) => Results.Ok(new
        {
            settings = store.SettingsList().Where(s => kind is null || s.Kind == kind)
                .Select(s => new { device_id = s.DeviceId, name = s.Name, kind = s.Kind, saved_at = s.SavedAt, revoked = s.Revoked }),
        }));

        app.MapGet("/devices/{id}/settings", (string id) =>
            store.Settings(id) is { } s
                ? Results.Text($"{{\"kind\":{JsonSerializer.Serialize(s.Kind)},\"saved_at\":{JsonSerializer.Serialize(s.SavedAt)},\"settings\":{s.Json}}}", "application/json")
                : Results.NotFound(new { error = "no settings for this device" }));

        app.MapPost("/sync/push", (PushRequest? req, HttpContext ctx) =>
        {
            var device = (string)ctx.Items[DeviceItem]!;
            if (req is not null && !string.IsNullOrEmpty(req.DeviceId) && req.DeviceId != device)
                return Results.Json(new { error = "device_id does not match the token" }, statusCode: StatusCodes.Status403Forbidden);
            var error = Validate(req, options);
            if (error is not null) return Results.BadRequest(new { error });
            return Results.Ok(store.Push(device, req!.Mutations));
        });

        app.MapGet("/sync/pull", (long? since, int? limit) =>
        {
            var s = since ?? 0;
            if (s < 0) return Results.BadRequest(new { error = "since must be >= 0" });
            var n = Math.Clamp(limit ?? DefaultPullLimit, 1, MaxPullLimit);
            return Results.Ok(store.Pull(s, n));
        });

        app.MapGet("/snapshot", (string? entity_type, string? after_type, string? after_id, int? limit) =>
        {
            if (entity_type is not null && !options.AcceptsEntityType(entity_type))
                return Results.BadRequest(new { error = $"unknown entity_type '{entity_type}'" });
            if ((after_type is null) != (after_id is null))
                return Results.BadRequest(new { error = "after_type and after_id go together" });
            var n = Math.Clamp(limit ?? DefaultPullLimit, 1, MaxPullLimit);
            return Results.Ok(store.Snapshot(entity_type, after_type, after_id, n));
        });

        app.MapPost("/media", async (HttpContext ctx) =>
        {
            var max = options.MaxBlobBytes;
            if (ctx.Request.ContentLength > max) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var limit = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = max;

            string? expected = ctx.Request.Query["hash"];
            if (string.IsNullOrEmpty(expected)) expected = null;
            else if (!BlobStore.IsHash(expected = expected.ToLowerInvariant()))
                return Results.BadRequest(new { error = "hash must be 64 hex characters (SHA-256)" });

            try
            {
                var saved = await blobs.SaveAsync(ctx.Request.Body, expected, max, ctx.RequestAborted);
                return saved.Created ? Results.Json(saved, statusCode: StatusCodes.Status201Created) : Results.Ok(saved);
            }
            catch (BlobStore.TooLargeException)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            catch (BlobStore.HashMismatchException ex)
            {
                return Results.BadRequest(new { error = "hash_mismatch", actual = ex.Actual });
            }
        });

        // Which of these contents the hub does not hold (body {"hashes": [...]}, at most 5000): a device that holds a
        // file listed here sends it again, and a device waiting for one stops asking for it at each sync.
        app.MapPost("/media/missing", (MissingRequest body) =>
        {
            var hashes = body.Hashes ?? [];
            if (hashes.Count > 5000) return Results.BadRequest(new { error = "at most 5000 hashes" });
            var missing = hashes.Select(h => h.ToLowerInvariant()).Where(h => BlobStore.IsHash(h) && !blobs.Exists(h)).Distinct().ToList();
            return Results.Ok(new { missing });
        });

        app.MapMethods("/media/{hash}", new[] { "GET", "HEAD" }, (string hash, HttpContext ctx) =>
        {
            hash = hash.ToLowerInvariant();
            if (!BlobStore.IsHash(hash)) return Results.BadRequest(new { error = "hash must be 64 hex characters (SHA-256)" });
            if (!blobs.Exists(hash)) return Results.NotFound(new { error = "unknown blob" });
            // Same hash = same bytes, forever: the client may cache it for good.
            ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.File(blobs.PathOf(hash), "application/octet-stream", enableRangeProcessing: true,
                entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{hash}\""));
        });

        // A small JPEG preview of a picture (see Thumbnails.cs): galleries show these, the original opens on demand.
        var thumbs = new Thumbnails(options, blobs);
        app.MapGet("/media/{hash}/thumb", async (string hash, HttpContext ctx) =>
        {
            hash = hash.ToLowerInvariant();
            if (!BlobStore.IsHash(hash)) return Results.BadRequest(new { error = "hash must be 64 hex characters (SHA-256)" });
            if (!blobs.Exists(hash)) return Results.NotFound(new { error = "unknown blob" });
            var file = await thumbs.GetAsync(hash, ctx.RequestAborted);
            if (file is null) return Results.Json(new { error = "not_a_picture" }, statusCode: StatusCodes.Status415UnsupportedMediaType);
            ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.File(file, "image/jpeg");
        });

        // A copy of a video that any phone decodes (see PlayableVideos.cs); 202 while it is being made.
        var playable = new PlayableVideos(options, blobs);
        app.MapGet("/media/{hash}/play", async (string hash, HttpContext ctx) =>
        {
            hash = hash.ToLowerInvariant();
            if (!BlobStore.IsHash(hash)) return Results.BadRequest(new { error = "hash must be 64 hex characters (SHA-256)" });
            if (!blobs.Exists(hash)) return Results.NotFound(new { error = "unknown blob" });
            var (state, file) = await playable.GetAsync(hash, ctx.RequestAborted);
            return state switch
            {
                PlayableVideos.State.Original or PlayableVideos.State.Ready => Results.File(file!, "video/mp4", enableRangeProcessing: true),
                PlayableVideos.State.Preparing => Results.Json(new { state = "preparing" }, statusCode: StatusCodes.Status202Accepted),
                PlayableVideos.State.NotAVideo => Results.Json(new { error = "not_a_video" }, statusCode: StatusCodes.Status415UnsupportedMediaType),
                _ => Results.Json(new { error = "conversion_failed" }, statusCode: StatusCodes.Status422UnprocessableEntity),
            };
        });

        DownloadRoutes.Map(app, store, board, options);
        ServerStatus.Map(app, store, board, computeJobs, options, blobs);
        ThreeDModels.Map(app, options, threeDModelConverter ?? new BlenderThreeDModelConverter(options.Blender));
        DeletedFiles.Map(app, store, computeJobs, blobs, options);
        ContentRemoval.Map(app, store, computeJobs, blobs, options);
        ComputeCache.Map(app, cache, options);
        ComputeRoutes.Map(app, computeJobs, computeCatalog, computeWorkers, blobs, app.Services.GetRequiredService<ComputeAttach>(), options);

        log.Info($"hub {Version} starting on {options.EffectiveUrl}, data in {options.DataDir}, {options.EntityTypes.Count} entity types");
        return app;
    }

    private static string? Validate(PushRequest? req, HubOptions options)
    {
        if (req is null) return "body required";
        if (req.Mutations is null) return "mutations required";
        if (req.Mutations.Count > MaxBatch) return $"at most {MaxBatch} mutations per batch";
        for (var i = 0; i < req.Mutations.Count; i++)
        {
            var m = req.Mutations[i];
            if (m is null) return $"mutations[{i}]: null";
            if (string.IsNullOrWhiteSpace(m.MutationId)) return $"mutations[{i}]: mutation_id required";
            if (string.IsNullOrWhiteSpace(m.EntityId)) return $"mutations[{i}]: entity_id required";
            if (!options.AcceptsEntityType(m.EntityType))
                return $"mutations[{i}]: unknown entity_type '{m.EntityType}'";
            if (m.BaseRev < 0) return $"mutations[{i}]: base_rev must be >= 0";
            if (!m.Deleted && m.Payload?.ValueKind != JsonValueKind.Object)
                return $"mutations[{i}]: payload must be a JSON object unless deleted";
        }
        return null;
    }
}
