using System.Text.Json;
using System.Text.Json.Nodes;
using MaomaoApp.Api;
using MaomaoApp.Core.Contracts;
using MaomaoApp.Core.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:51888");

builder.Services.AddSingleton(_ =>
{
    var dbPath = builder.Configuration["Database:Path"];
    var database = new Database(dbPath);
    database.EnsureCreated();
    return database;
});
builder.Services.AddSingleton<DraftRepository>();
builder.Services.AddSingleton<OzonAccountRepository>();
builder.Services.AddSingleton<AppSettingRepository>();
builder.Services.AddSingleton<LocalCacheRepository>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<AppApiService>();
builder.Services.AddSingleton<CatalogResolverService>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.WriteIndented = false;
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    context.Response.Headers["Access-Control-Allow-Origin"] = "*";
    context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE, OPTIONS";
    context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization";

    if (HttpMethods.IsOptions(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return;
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["Access-Control-Allow-Origin"] = "*";
    }
});

app.MapGet("/", () => Results.Redirect("/index.html"));
app.MapGet("/health", () => new HealthInfo
{
    Status = "ok",
    ServerTime = DateTimeOffset.UtcNow
});
app.MapGet("/api/health", () => new HealthInfo
{
    Status = "ok",
    ServerTime = DateTimeOffset.UtcNow
});
app.MapGet("/api/db", (Database db) => new { path = db.DbPath });
app.MapGet("/api/image", async (string url, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(url))
    {
        return Results.BadRequest(new { error = "url_required" });
    }

    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
    {
        return Results.BadRequest(new { error = "invalid_url" });
    }

    var client = httpClientFactory.CreateClient();
    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
    request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
    request.Headers.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.8");
    if (uri.Host.EndsWith("1688.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith("alicdn.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith("alibaba.com", StringComparison.OrdinalIgnoreCase))
    {
        request.Headers.Referrer = new Uri("https://detail.1688.com/");
        request.Headers.TryAddWithoutValidation("Origin", "https://detail.1688.com");
        request.Headers.TryAddWithoutValidation("Referer", "https://detail.1688.com/");
    }

    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    if (!response.IsSuccessStatusCode)
    {
        return Results.StatusCode((int)response.StatusCode);
    }

    var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
    var bytes = await response.Content.ReadAsByteArrayAsync();
    return Results.File(bytes, contentType);
});

app.MapGet("/api/accounts", (AppApiService service) => Results.Ok(service.GetAccounts()));
app.MapGet("/api/accounts/current", (AppApiService service) =>
{
    var current = service.GetCurrentAccount();
    return current is null ? Results.NotFound() : Results.Ok(current);
});
app.MapPost("/api/accounts", (CreateAccountRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.SellerId) || string.IsNullOrWhiteSpace(request.ApiKey))
    {
        return Results.BadRequest(new { error = "seller_id_and_api_key_required" });
    }

    var created = service.CreateAccount(request.Name, request.SellerId.Trim(), request.ApiKey.Trim(), request.SetCurrent);
    return Results.Ok(created);
});
app.MapDelete("/api/accounts/{id}", (string id, AppApiService service) =>
{
    return service.DeleteAccount(id) ? Results.Ok(new { ok = true }) : Results.NotFound();
});
app.MapPost("/api/accounts/{id}/current", (string id, AppApiService service) =>
{
    return service.SetCurrentAccount(id) ? Results.Ok(new { ok = true }) : Results.NotFound();
});

app.MapGet("/api/model/settings", (AppApiService service) => Results.Ok(service.GetModelSettings()));
app.MapPut("/api/model/settings", (SaveModelSettingsRequest request, AppApiService service) =>
{
    service.SaveModelSettings(
        request.ApiBase,
        request.ApiKey,
        request.Model,
        request.ImageModel,
        request.Providers,
        request.CurrentProviderId,
        request.ImageApiBase,
        request.ImageApiKey,
        request.ImageProviders,
        request.CurrentImageProviderId);
    return Results.Ok(service.GetModelSettings());
});
app.MapGet("/api/ozon/attributes/filter", (AppApiService service) => Results.Ok(service.GetBlockedAttributeSettings()));
app.MapPut("/api/ozon/attributes/filter", (SaveAttributeFilterRequest request, AppApiService service) =>
{
    return Results.Ok(service.SaveBlockedAttributeSettings(request.BlockedIds, request.DefaultValueIds, request.DefaultMapText, request.ScopedDefaultMapText));
});
app.MapGet("/api/model/models", async (string? apiBase, string? apiKey, AppApiService service) =>
{
    try
    {
        var models = await service.LoadAvailableModelsAsync(apiBase, apiKey);
        return Results.Ok(new { models });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/model/chat", async (ModelChatRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.Prompt))
    {
        return Results.BadRequest(new { error = "prompt_required" });
    }

    try
    {
        var output = await service.TestModelChatAsync(request.ApiBase, request.ApiKey, request.Model, request.Prompt);
        return Results.Ok(new { output });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/model/image", async (ModelImageRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.Prompt))
    {
        return Results.BadRequest(new { error = "prompt_required" });
    }

    try
    {
        var result = await service.TestModelImageAsync(request.ApiBase, request.ApiKey, request.Model, request.Prompt, request.Size);
        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/products/list", async (ProductListWebRequest request, AppApiService service) =>
{
    try
    {
        var page = await service.LoadProductsAsync(request);
        return Results.Ok(page);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/orders/list", async (OrderListWebRequest request, AppApiService service) =>
{
    try
    {
        var page = await service.LoadOrdersAsync(request);
        return Results.Ok(page);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/categories/tree", async (CategoryTreeRequest request, AppApiService service) =>
{
    try
    {
        var tree = await service.LoadCategoryTreeAsync(request.ForceRefresh);
        return Results.Ok(tree);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/categories/translate", async (CategoryTranslateRequest request, AppApiService service) =>
{
    try
    {
        var map = await service.TranslateCategoryNamesAsync(request.Names ?? new List<string>());
        return Results.Ok(new { translations = map });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/categories/attributes", async (CategoryAttributesRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.CategoryId))
    {
        return Results.BadRequest(new { error = "category_id_required" });
    }

    try
    {
        var attrs = await service.LoadCategoryAttributesAsync(request.CategoryId.Trim(), request.TypeId?.Trim());
        return Results.Ok(new { items = attrs });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/categories/attributes/full", async (CategoryAttributesFullRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.CategoryId))
    {
        return Results.BadRequest(new { error = "category_id_required" });
    }

    try
    {
        var attrs = await service.LoadCategoryAttributesWithValuesAsync(
            request.CategoryId.Trim(),
            request.TypeId?.Trim(),
            request.ValuesLimit is > 0 ? request.ValuesLimit.Value : 30,
            request.IncludeValues is not false);
        return Results.Ok(new { items = attrs });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/categories/attribute/values", async (CategoryAttributeValuesRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.CategoryId))
    {
        return Results.BadRequest(new { error = "category_id_required" });
    }
    if (string.IsNullOrWhiteSpace(request.AttributeId))
    {
        return Results.BadRequest(new { error = "attribute_id_required" });
    }

    try
    {
        var values = await service.LoadAttributeValuesForEditorAsync(
            request.CategoryId.Trim(),
            request.TypeId?.Trim(),
            request.AttributeId.Trim(),
            request.ForceRefresh == true);
        return Results.Ok(new { values });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/catalog/resolver/recommend", async (CatalogResolverRecommendRequest request, CatalogResolverService service) =>
{
    try
    {
        return Results.Ok(await service.RecommendForDraftAsync(request));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/catalog/resolver/schema", async (CatalogResolverSchemaRequest request, CatalogResolverService service) =>
{
    try
    {
        return Results.Ok(await service.LoadEditorSchemaAsync(request));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/catalog/resolver/options", async (CatalogResolverOptionsRequest request, CatalogResolverService service) =>
{
    try
    {
        return Results.Ok(await service.LoadAttributeOptionsAsync(request));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/categories/attributes/local", async (CategoryAttributesRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.CategoryId))
    {
        return Results.BadRequest(new { error = "category_id_required" });
    }

    try
    {
        var data = await service.LoadLocalCategoryAttributesAsync(request.CategoryId.Trim(), request.TypeId?.Trim());
        return Results.Ok(data);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/catalog/warehouse/sync/start", (AppApiService service) =>
{
    try
    {
        return Results.Ok(service.StartCatalogWarehouseSync());
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/ozon/catalog/warehouse/sync/restart-values", (AppApiService service) =>
{
    try
    {
        return Results.Ok(service.RestartCatalogWarehouseValueSync());
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapGet("/api/ozon/catalog/warehouse/sync/status", (AppApiService service) => Results.Ok(service.GetCatalogWarehouseSyncStatus()));
app.MapGet("/api/ozon/catalog/warehouse/stats", (AppApiService service) => Results.Ok(service.GetCatalogWarehouseStats()));
app.MapPost("/api/ozon/catalog/warehouse/attribute-zh-clean", (AppApiService service) =>
{
    try
    {
        return Results.Ok(service.CleanDirtyAttributeZhMappings());
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapGet("/api/ozon/local/translations", (AppApiService service) => Results.Ok(service.GetLocalTranslationMap()));
app.MapPost("/api/ozon/catalog/warehouse/zh-backfill/start", (AppApiService service) =>
{
    try
    {
        return Results.Ok(service.StartLocalZhBackfill());
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapGet("/api/ozon/catalog/warehouse/zh-backfill/status", (AppApiService service) => Results.Ok(service.GetLocalZhBackfillStatus()));

app.MapPost("/api/ozon/categories/recommend", async (CategoryRecommendRequest request, AppApiService service) =>
{
    try
    {
        var result = await service.RecommendCategoryLeafAsync(
            request.Title,
            request.Description,
            request.Tags,
            request.ApiBase,
            request.ApiKey,
            request.Model);
        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/ozon/categories/autofill-required", async (CategoryRequiredAutofillRequest request, AppApiService service) =>
{
    if (request.DescriptionCategoryId <= 0)
    {
        return Results.BadRequest(new { error = "description_category_id_required" });
    }

    try
    {
        var result = await service.AutoFillRequiredAttributesAsync(
            request.DescriptionCategoryId,
            request.TypeId,
            request.ModelName,
            request.Title,
            request.Description,
            request.Tags,
            request.Attributes,
            request.ApiBase,
            request.ApiKey,
            request.Model);
        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapGet("/api/drafts", (int? limit, AppApiService service) =>
{
    var items = service.ListDrafts(Math.Clamp(limit ?? 200, 1, 500));
    return Results.Ok(new { items });
});
app.MapGet("/api/drafts/{id}", (string id, AppApiService service) =>
{
    var item = service.GetDraft(id);
    return item is null ? Results.NotFound() : Results.Ok(item);
});
app.MapPut("/api/drafts/{id}", (string id, UpdateDraftPayloadRequest request, AppApiService service) =>
{
    if (request.Payload.ValueKind == JsonValueKind.Undefined)
    {
        return Results.BadRequest(new { error = "payload_required" });
    }

    var updated = service.UpdateDraftPayload(id, request.Payload);
    return updated is null ? Results.NotFound() : Results.Ok(updated);
});
app.MapDelete("/api/drafts/{id}", (string id, AppApiService service) =>
{
    return service.DeleteDraft(id) ? Results.Ok(new { ok = true }) : Results.NotFound();
});
app.MapPost("/api/drafts/{id}/publish", async (string id, AppApiService service) =>
{
    try
    {
        var draft = await service.PublishDraftAsync(id);
        return Results.Ok(draft);
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/drafts/{id}/status", async (string id, AppApiService service) =>
{
    try
    {
        var draft = await service.RefreshDraftPublishStatusAsync(id);
        return Results.Ok(draft);
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapPost("/api/drafts/status/latest", async (AppApiService service) =>
{
    try
    {
        var draft = await service.RefreshLatestDraftPublishStatusAsync();
        return draft is null ? Results.Ok(new { item = (object?)null }) : Results.Ok(new { item = draft });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

// plugin-compatible draft bridge endpoints
app.MapPost("/api/ozon/drafts", (JsonElement request, AppApiService service) =>
{
    var draft = service.CreateDraftFromIncomingJson(request, "plugin");
    return Results.Ok(new { draft.Id, draft.Source, draft.Status, draft.CreatedAt });
});
app.MapGet("/api/ozon/drafts", (int? limit, AppApiService service) =>
{
    var items = service.ListDraftRaw(Math.Clamp(limit ?? 50, 1, 200));
    return Results.Ok(items.Select(item => new
    {
        item.Id,
        item.Source,
        item.Status,
        item.CreatedAt,
        item.UpdatedAt
    }));
});
app.MapGet("/api/ozon/drafts/{id}", (string id, AppApiService service) =>
{
    var item = service.GetDraftRaw(id);
    return item is null
        ? Results.NotFound()
        : Results.Ok(new
        {
            item.Id,
            item.Source,
            item.Status,
            item.PayloadJson,
            item.CreatedAt,
            item.UpdatedAt
        });
});
app.MapPost("/api/ozon/drafts/{id}/status", (string id, DraftStatusUpdateRequest request, AppApiService service) =>
{
    if (string.IsNullOrWhiteSpace(request.Status))
    {
        return Results.BadRequest(new { error = "status_required" });
    }

    return service.UpdateDraftStatus(id, request.Status.Trim())
        ? Results.Ok(new { ok = true })
        : Results.NotFound();
});
app.MapPut("/api/ozon/drafts/{id}", (string id, UpdateDraftPayloadRequest request, AppApiService service) =>
{
    if (request.Payload.ValueKind == JsonValueKind.Undefined)
    {
        return Results.BadRequest(new { error = "payload_required" });
    }

    var updated = service.UpdateDraftPayload(id, request.Payload);
    return updated is null ? Results.NotFound() : Results.Ok(new { ok = true });
});
app.MapDelete("/api/ozon/drafts/{id}", (string id, AppApiService service) =>
{
    return service.DeleteDraft(id)
        ? Results.Ok(new { ok = true })
        : Results.NotFound();
});
app.MapPost("/api/report", (JsonElement request, AppApiService service) =>
{
    var draft = service.CreateDraftFromIncomingJson(request, "plugin");
    return Results.Ok(new { draft.Id, draft.Source, draft.Status, draft.CreatedAt });
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    _ = Task.Run(async () =>
    {
        try
        {
            await app.Services.GetRequiredService<AppApiService>().WarmupCategoryTreeCacheAsync();
        }
        catch
        {
            // ignore warmup failures
        }
    });
});
app.Run();
