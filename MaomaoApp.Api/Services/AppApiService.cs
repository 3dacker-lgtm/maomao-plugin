
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using MaomaoApp.Core.Models;
using MaomaoApp.Core.Storage;

namespace MaomaoApp.Api;

public sealed class AppApiService
{
    private static readonly Dictionary<string, string> OzonZhGlossary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Бренд"] = "品牌",
        ["Материал"] = "材质",
        ["Комплектация"] = "配置",
        ["Тип"] = "类型",
        ["Пол"] = "性别",
        ["Цвет"] = "颜色",
        ["Размер"] = "尺寸",
        ["Модель"] = "型号",
        ["Название"] = "名称",
        ["Вес"] = "重量",
        ["Страна производства"] = "生产国"
    };
    private const string OzonBaseUrl = "https://api-seller.ozon.ru";
    private const string DefaultModelApiBase = "https://timesniper.club/v1";
    private const string DefaultModelApiKey = "sk-wn1otkHTMN03IBDte49KmSlRKzj6QLXLrT14sgM4Jdh8kXG5";
    private const string DefaultModelName = "gpt-5.1-codex";
    private const string DefaultImageModelName = "gpt-image-1";
    private const string ModelApiBaseSettingKey = "model.api_base";
    private const string ModelApiKeySettingKey = "model.api_key";
    private const string ModelNameSettingKey = "model.name";
    private const string ModelImageNameSettingKey = "model.image_name";
    private const string ModelProvidersSettingKey = "model.providers";
    private const string ModelCurrentProviderIdSettingKey = "model.provider_current";
    private const string ModelImageApiBaseSettingKey = "model.image_api_base";
    private const string ModelImageApiKeySettingKey = "model.image_api_key";
    private const string ModelImageProvidersSettingKey = "model.image_providers";
    private const string ModelImageCurrentProviderIdSettingKey = "model.image_provider_current";
    private const string OzonBlockedAttributeIdsSettingKey = "ozon.attribute.block_ids";
    private const string OzonAttributeDefaultMapSettingKey = "ozon.attribute.default_map";
    private const string OzonAttributeScopedDefaultMapSettingKey = "ozon.attribute.scoped_default_map";
    private const string OzonZhBackfillAttrCursorSettingKey = "ozon.zh_backfill.attr_id_cursor";
    private const int ModelChatMaxOutputTokens = 1600;
    private static readonly HashSet<long> KnownNonValueAttributeIds = new(new long[]
    {
        85, 4180, 4191, 4383, 4384, 4385, 4386, 4389,
        8789, 8790, 9024, 9048, 9070, 11254,
        21837, 21841, 21845, 22273, 22390, 23171,
        23028, 23029, 23030
    });
    private static readonly string CategoryTreeCachePath = Path.Combine(AppContext.BaseDirectory, "data", "ozon_category_tree_full.json");
    private static readonly string CategoryAttrCatalogCachePath = Path.Combine(AppContext.BaseDirectory, "data", "ozon_category_attr_catalog.json");
    private static readonly string CategoryAttrValuesCachePath = Path.Combine(AppContext.BaseDirectory, "data", "ozon_attribute_values_cache.json");
    private static readonly ConcurrentDictionary<string, byte> AttributeValuesNotFoundCache = new();
    private static readonly int OzonGlobalMaxConcurrency = Math.Clamp(GetEnvInt("MM_OZON_MAX_CONCURRENCY", 8), 1, 32);
    private static readonly TimeSpan OzonGlobalMinInterval = TimeSpan.FromMilliseconds(Math.Clamp(GetEnvInt("MM_OZON_MIN_INTERVAL_MS", 120), 50, 3000));
    private static readonly int WarehouseSyncWorkerCount = Math.Clamp(GetEnvInt("MM_WAREHOUSE_SYNC_WORKERS", Math.Min(Environment.ProcessorCount, 16)), 1, 32);

    private readonly DraftRepository _draftRepository;
    private readonly OzonAccountRepository _accountRepository;
    private readonly AppSettingRepository _appSettingRepository;
    private readonly LocalCacheRepository _localCacheRepository;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly HttpClient _httpClient;
    private readonly object _catalogInitLock = new();
    private readonly object _attrValueCacheLock = new();
    private readonly object _attrValuePrewarmLock = new();
    private readonly object _localZhBackfillLock = new();
    private readonly object _catalogWarehouseSyncLock = new();
    private readonly object _warehouseDbWriteLock = new();
    private readonly object _attributeValuesEndpointLock = new();
    private readonly SemaphoreSlim _attributeValuesProbeGate = new(1, 1);
    private readonly SemaphoreSlim _ozonConcurrencyGate = new(OzonGlobalMaxConcurrency, OzonGlobalMaxConcurrency);
    private readonly object _ozonRateLock = new();
    private JsonObject? _attrValueCache;
    private DateTimeOffset _ozonNextAllowedAt = DateTimeOffset.MinValue;
    private string? _attributeValuesEndpointPath;
    private DateTimeOffset _attributeValuesEndpointNextProbeAt = DateTimeOffset.MinValue;
    private CatalogInitState _catalogInitState = CatalogInitState.Idle();
    private Task? _catalogInitTask;
    private AttrValuePrewarmState _attrValuePrewarmState = AttrValuePrewarmState.Idle();
    private Task? _attrValuePrewarmTask;
    private LocalZhBackfillState _localZhBackfillState = LocalZhBackfillState.Idle();
    private Task? _localZhBackfillTask;
    private CatalogWarehouseSyncState _catalogWarehouseSyncState = CatalogWarehouseSyncState.Idle();
    private Task? _catalogWarehouseSyncTask;

    public AppApiService(
        DraftRepository draftRepository,
        OzonAccountRepository accountRepository,
        AppSettingRepository appSettingRepository,
        LocalCacheRepository localCacheRepository,
        IHttpClientFactory httpClientFactory)
    {
        _draftRepository = draftRepository;
        _accountRepository = accountRepository;
        _appSettingRepository = appSettingRepository;
        _localCacheRepository = localCacheRepository;
        _httpClientFactory = httpClientFactory;
        _httpClient = httpClientFactory.CreateClient();
    }

    public IReadOnlyList<OzonAccount> GetAccounts() => _accountRepository.GetAll();

    public OzonAccount? GetCurrentAccount()
        => _accountRepository.GetAll().FirstOrDefault(a => a.IsCurrent);

    public OzonAccount CreateAccount(string? name, string sellerId, string apiKey, bool? setCurrent)
    {
        var shouldSetCurrent = setCurrent ?? _accountRepository.GetAll().Count == 0;
        var id = _accountRepository.Create(string.IsNullOrWhiteSpace(name) ? null : name.Trim(), sellerId, apiKey, shouldSetCurrent);
        return _accountRepository.GetAll().First(a => a.Id == id);
    }

    public bool DeleteAccount(string id)
    {
        var exists = _accountRepository.GetAll().Any(a => a.Id == id);
        if (!exists) return false;
        _accountRepository.Delete(id);
        return true;
    }

    public bool SetCurrentAccount(string id)
    {
        var exists = _accountRepository.GetAll().Any(a => a.Id == id);
        if (!exists) return false;
        _accountRepository.SetCurrent(id);
        return true;
    }

    public object GetModelSettings()
    {
        var apiBase = _appSettingRepository.Get(ModelApiBaseSettingKey);
        var apiKey = _appSettingRepository.Get(ModelApiKeySettingKey);
        var model = _appSettingRepository.Get(ModelNameSettingKey);
        var imageModel = _appSettingRepository.Get(ModelImageNameSettingKey);
        var imageApiBase = _appSettingRepository.Get(ModelImageApiBaseSettingKey);
        var imageApiKey = _appSettingRepository.Get(ModelImageApiKeySettingKey);
        var providersRaw = _appSettingRepository.Get(ModelProvidersSettingKey);
        var imageProvidersRaw = _appSettingRepository.Get(ModelImageProvidersSettingKey);
        var providers = ParseModelProviders(providersRaw);
        var imageProviders = ParseModelProviders(imageProvidersRaw);
        if (providers.Count == 0)
        {
            providers.Add(new ModelProviderCfg(
                Id: "default",
                Name: "????",
                ApiBase: string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase!.Trim(),
                ApiKey: string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey!.Trim()));
        }
        if (imageProviders.Count == 0)
        {
            imageProviders.Add(new ModelProviderCfg(
                Id: "img_default",
                Name: "??????",
                ApiBase: string.IsNullOrWhiteSpace(imageApiBase) ? (string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase!.Trim()) : imageApiBase!.Trim(),
                ApiKey: string.IsNullOrWhiteSpace(imageApiKey) ? (string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey!.Trim()) : imageApiKey!.Trim()));
        }
        var currentProviderId = (_appSettingRepository.Get(ModelCurrentProviderIdSettingKey) ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(currentProviderId) || providers.All(x => !string.Equals(x.Id, currentProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            currentProviderId = providers[0].Id;
        }
        var currentImageProviderId = (_appSettingRepository.Get(ModelImageCurrentProviderIdSettingKey) ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(currentImageProviderId) || imageProviders.All(x => !string.Equals(x.Id, currentImageProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            currentImageProviderId = imageProviders[0].Id;
        }
        var current = providers.First(x => string.Equals(x.Id, currentProviderId, StringComparison.OrdinalIgnoreCase));
        var currentImage = imageProviders.First(x => string.Equals(x.Id, currentImageProviderId, StringComparison.OrdinalIgnoreCase));
        var selected = string.IsNullOrWhiteSpace(model) ? DefaultModelName : model!.Trim();
        var selectedImageModel = string.IsNullOrWhiteSpace(imageModel) ? DefaultImageModelName : imageModel!.Trim();
        return new
        {
            apiBase = current.ApiBase,
            apiKey = current.ApiKey,
            model = selected,
            imageApiBase = currentImage.ApiBase,
            imageApiKey = currentImage.ApiKey,
            imageModel = selectedImageModel,
            currentProviderId,
            currentImageProviderId,
            providers = providers.Select(x => new
            {
                id = x.Id,
                name = x.Name,
                apiBase = x.ApiBase,
                apiKey = x.ApiKey
            }).ToList(),
            imageProviders = imageProviders.Select(x => new
            {
                id = x.Id,
                name = x.Name,
                apiBase = x.ApiBase,
                apiKey = x.ApiKey
            }).ToList()
        };
    }

    public void SaveModelSettings(
        string? apiBase,
        string? apiKey,
        string? model,
        string? imageModel,
        IEnumerable<ModelProviderRequest>? providers = null,
        string? currentProviderId = null,
        string? imageApiBase = null,
        string? imageApiKey = null,
        IEnumerable<ModelProviderRequest>? imageProviders = null,
        string? currentImageProviderId = null)
    {
        var selected = string.IsNullOrWhiteSpace(model) ? DefaultModelName : model.Trim();
        var selectedImageModel = string.IsNullOrWhiteSpace(imageModel) ? DefaultImageModelName : imageModel.Trim();
        var normalizedProviders = NormalizeModelProviders(
            providers,
            fallbackApiBase: apiBase,
            fallbackApiKey: apiKey);
        var normalizedImageProviders = NormalizeModelProviders(
            imageProviders,
            fallbackApiBase: imageApiBase ?? apiBase,
            fallbackApiKey: imageApiKey ?? apiKey);
        if (normalizedProviders.Count == 0)
        {
            normalizedProviders.Add(new ModelProviderCfg(
                Id: "default",
                Name: "????",
                ApiBase: string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase!.Trim(),
                ApiKey: string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey!.Trim()));
        }
        if (normalizedImageProviders.Count == 0)
        {
            normalizedImageProviders.Add(new ModelProviderCfg(
                Id: "img_default",
                Name: "??????",
                ApiBase: string.IsNullOrWhiteSpace(imageApiBase) ? (string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase!.Trim()) : imageApiBase!.Trim(),
                ApiKey: string.IsNullOrWhiteSpace(imageApiKey) ? (string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey!.Trim()) : imageApiKey!.Trim()));
        }

        var selectedProviderId = string.IsNullOrWhiteSpace(currentProviderId)
            ? normalizedProviders[0].Id
            : currentProviderId.Trim();
        if (normalizedProviders.All(x => !string.Equals(x.Id, selectedProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            selectedProviderId = normalizedProviders[0].Id;
        }
        var selectedImageProviderId = string.IsNullOrWhiteSpace(currentImageProviderId)
            ? normalizedImageProviders[0].Id
            : currentImageProviderId.Trim();
        if (normalizedImageProviders.All(x => !string.Equals(x.Id, selectedImageProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            selectedImageProviderId = normalizedImageProviders[0].Id;
        }
        var current = normalizedProviders.First(x => string.Equals(x.Id, selectedProviderId, StringComparison.OrdinalIgnoreCase));
        var currentImage = normalizedImageProviders.First(x => string.Equals(x.Id, selectedImageProviderId, StringComparison.OrdinalIgnoreCase));

        _appSettingRepository.Set(ModelApiBaseSettingKey, current.ApiBase);
        _appSettingRepository.Set(ModelApiKeySettingKey, current.ApiKey);
        _appSettingRepository.Set(ModelNameSettingKey, selected);
        _appSettingRepository.Set(ModelImageNameSettingKey, selectedImageModel);
        _appSettingRepository.Set(ModelImageApiBaseSettingKey, currentImage.ApiBase);
        _appSettingRepository.Set(ModelImageApiKeySettingKey, currentImage.ApiKey);
        _appSettingRepository.Set(ModelCurrentProviderIdSettingKey, selectedProviderId);
        _appSettingRepository.Set(ModelImageCurrentProviderIdSettingKey, selectedImageProviderId);
        _appSettingRepository.Set(ModelProvidersSettingKey, JsonSerializer.Serialize(normalizedProviders));
        _appSettingRepository.Set(ModelImageProvidersSettingKey, JsonSerializer.Serialize(normalizedImageProviders));
    }

    private static List<ModelProviderCfg> ParseModelProviders(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<ModelProviderCfg>();
        try
        {
            var list = JsonSerializer.Deserialize<List<ModelProviderCfg>>(raw);
            return NormalizeModelProviders(
                list?.Select(x => new ModelProviderRequest(x.Id, x.Name, x.ApiBase, x.ApiKey)),
                fallbackApiBase: null,
                fallbackApiKey: null);
        }
        catch
        {
            return new List<ModelProviderCfg>();
        }
    }

    private static List<ModelProviderCfg> NormalizeModelProviders(
        IEnumerable<ModelProviderRequest>? providers,
        string? fallbackApiBase,
        string? fallbackApiKey)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = new List<ModelProviderCfg>();
        foreach (var row in providers ?? Array.Empty<ModelProviderRequest>())
        {
            var apiBase = (row?.ApiBase ?? string.Empty).Trim();
            var apiKey = (row?.ApiKey ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(apiBase) || string.IsNullOrWhiteSpace(apiKey)) continue;
            var id = string.IsNullOrWhiteSpace(row?.Id) ? Guid.NewGuid().ToString("N") : row!.Id!.Trim();
            if (!seen.Add(id)) continue;
            var name = string.IsNullOrWhiteSpace(row?.Name) ? $"来源 {output.Count + 1}" : row!.Name!.Trim();
            output.Add(new ModelProviderCfg(id, name, apiBase, apiKey));
        }
        if (output.Count == 0)
        {
            var baseUrl = string.IsNullOrWhiteSpace(fallbackApiBase) ? DefaultModelApiBase : fallbackApiBase.Trim();
            var key = string.IsNullOrWhiteSpace(fallbackApiKey) ? DefaultModelApiKey : fallbackApiKey.Trim();
            output.Add(new ModelProviderCfg("default", "默认来源", baseUrl, key));
        }
        return output;
    }

    public object GetBlockedAttributeSettings()
    {
        var mapText = _appSettingRepository.Get(OzonAttributeDefaultMapSettingKey) ?? string.Empty;
        var scopedMapText = _appSettingRepository.Get(OzonAttributeScopedDefaultMapSettingKey) ?? string.Empty;
        var map = ParseDefaultValueMap(mapText);
        return new
        {
            blockedIds = Array.Empty<long>(),
            blockedIdsText = string.Empty,
            defaultMapText = mapText,
            scopedDefaultMapText = scopedMapText,
            defaultMap = map.Select(x => new { id = x.Key, value = x.Value }).ToList()
        };
    }

    public object SaveBlockedAttributeSettings(string? blockedIdsText, string? defaultValueIdsText, string? defaultMapText, string? scopedDefaultMapText)
    {
        var text = defaultMapText?.Trim() ?? string.Empty;
        var scopedText = scopedDefaultMapText?.Trim() ?? string.Empty;
        _appSettingRepository.Set(OzonBlockedAttributeIdsSettingKey, string.Empty);
        _appSettingRepository.Set(OzonAttributeDefaultMapSettingKey, text);
        _appSettingRepository.Set(OzonAttributeScopedDefaultMapSettingKey, scopedText);
        var map = ParseDefaultValueMap(text);
        return new
        {
            blockedIds = Array.Empty<long>(),
            blockedIdsText = string.Empty,
            defaultMapText = text,
            scopedDefaultMapText = scopedText,
            defaultMap = map.Select(x => new { id = x.Key, value = x.Value }).ToList()
        };
    }

    public async Task<List<string>> LoadAvailableModelsAsync(string? apiBase, string? apiKey)
    {
        var resolved = ResolveModelConnection(apiBase, apiKey);
        var baseUrl = resolved.ApiBase;
        var key = resolved.ApiKey;
        var endpoint = NormalizeModelsEndpoint(baseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Add("Authorization", $"Bearer {key}");
        using var response = await _httpClient.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var error = TryReadJsonErrorMessage(raw) ?? $"HTTP {(int)response.StatusCode}";
            throw new InvalidOperationException($"load_models_failed: {error}");
        }

        return ParseModelIds(raw);
    }

    public async Task<string> TestModelChatAsync(string? apiBase, string? apiKey, string? model, string prompt)
    {
        var resolved = ResolveModelConnection(apiBase, apiKey);
        var baseUrl = resolved.ApiBase;
        var key = resolved.ApiKey;
        var modelName = string.IsNullOrWhiteSpace(model) ? DefaultModelName : model.Trim();
        var endpoint = NormalizeChatCompletionsEndpoint(baseUrl);

        var body = new JsonObject
        {
            ["model"] = modelName,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = prompt
                }
            },
            ["max_tokens"] = ModelChatMaxOutputTokens,
            ["response_format"] = new JsonObject
            {
                ["type"] = "text"
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("Authorization", $"Bearer {key}");
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _httpClient.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var error = TryReadJsonErrorMessage(raw) ?? $"HTTP {(int)response.StatusCode}";
            // Some model gateways only support /responses and return non-2xx for /chat/completions.
            var fallbackText = await TryTestResponsesAsync(baseUrl, key, modelName, prompt);
            if (!string.IsNullOrWhiteSpace(fallbackText))
            {
                return fallbackText;
            }

            throw new InvalidOperationException($"chat_test_failed: {error}");
        }

        var text = ExtractAssistantText(raw);
        if (!string.IsNullOrWhiteSpace(text) && !LooksLikeEmptyChatCompletion(raw, text))
        {
            return text;
        }

        // fallback: try responses API for newer models that return empty chat.completions content
        var responsesText = await TryTestResponsesAsync(baseUrl, key, modelName, prompt);
        if (!string.IsNullOrWhiteSpace(responsesText))
        {
            return responsesText;
        }

        // Some OpenAI-compatible gateways return choices[].message.content=null for the first payload.
        // Retry chat.completions with alternate payloads before giving up.
        var retryChatText = await TryTestChatCompletionsFallbackAsync(endpoint, key, modelName, prompt);
        if (!string.IsNullOrWhiteSpace(retryChatText))
        {
            return retryChatText;
        }

        // Some gateways return non-standard/empty text for both endpoints.
        // Return raw payload so frontend can still try fallback parsing.
        return raw;
    }


    public async Task<object> TestModelImageAsync(string? apiBase, string? apiKey, string? model, string prompt, string? size)
    {
        var resolved = ResolveImageModelConnection(apiBase, apiKey);
        var baseUrl = resolved.ApiBase;
        var key = resolved.ApiKey;
        var modelName = string.IsNullOrWhiteSpace(model) ? DefaultImageModelName : model.Trim();
        var imageEndpoint = NormalizeImageGenerationsEndpoint(baseUrl);
        var responsesEndpoint = NormalizeResponsesEndpoint(baseUrl);
        var safeSize = NormalizeImageSize(size);
        using var imageClient = _httpClientFactory.CreateClient();
        imageClient.Timeout = TimeSpan.FromMinutes(5);

        var attempts = new List<(string Variant, string Endpoint, JsonObject Body)>
        {
            (
                "images:generation+b64_json",
                imageEndpoint,
                new JsonObject
                {
                    ["model"] = modelName,
                    ["prompt"] = prompt,
                    ["size"] = safeSize,
                    ["n"] = 1,
                    ["response_format"] = "b64_json"
                }
            ),
            (
                "images:generation+default",
                imageEndpoint,
                new JsonObject
                {
                    ["model"] = modelName,
                    ["prompt"] = prompt,
                    ["size"] = safeSize,
                    ["n"] = 1
                }
            ),
            (
                "responses:image_generation_tool",
                responsesEndpoint,
                new JsonObject
                {
                    ["model"] = modelName,
                    ["input"] = prompt,
                    ["tools"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "image_generation",
                            ["size"] = safeSize
                        }
                    }
                }
            ),
            (
                "responses:modalities_image",
                responsesEndpoint,
                new JsonObject
                {
                    ["model"] = modelName,
                    ["input"] = prompt,
                    ["modalities"] = new JsonArray { "image" }
                }
            )
        };

        var diagnostics = new List<string>();
        foreach (var attempt in attempts)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, attempt.Endpoint);
            request.Headers.Add("Authorization", $"Bearer {key}");
            request.Content = new StringContent(attempt.Body.ToJsonString(), Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            string raw;
            try
            {
                response = await imageClient.SendAsync(request);
                raw = await response.Content.ReadAsStringAsync();
            }
            catch (TaskCanceledException)
            {
                diagnostics.Add($"{attempt.Variant} timeout(>{imageClient.Timeout.TotalSeconds:0}s)");
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                diagnostics.Add($"{attempt.Variant} {(int)response.StatusCode}: {BuildHttpErrorSummary(raw)}");
                response.Dispose();
                continue;
            }
            response.Dispose();

            if (TryExtractImageResult(raw, out var imageUrl))
            {
                return new
                {
                    imageUrl,
                    raw
                };
            }

            diagnostics.Add($"{attempt.Variant} 200: no_image_in_response");
        }

        var diagText = diagnostics.Count == 0
            ? "no_attempt_executed"
            : string.Join(" | ", diagnostics.Take(4));
        throw new InvalidOperationException(
            $"image_test_failed: endpoint={imageEndpoint}; model={modelName}; detail={diagText}");
    }

    private (string ApiBase, string ApiKey) ResolveModelConnection(string? apiBase, string? apiKey)
    {
        var explicitApiBase = (apiBase ?? string.Empty).Trim();
        var explicitApiKey = (apiKey ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(explicitApiBase) && !string.IsNullOrWhiteSpace(explicitApiKey))
        {
            return (explicitApiBase, explicitApiKey);
        }

        var settingsApiBase = (_appSettingRepository.Get(ModelApiBaseSettingKey) ?? string.Empty).Trim();
        var settingsApiKey = (_appSettingRepository.Get(ModelApiKeySettingKey) ?? string.Empty).Trim();
        var providers = ParseModelProviders(_appSettingRepository.Get(ModelProvidersSettingKey));
        var currentProviderId = (_appSettingRepository.Get(ModelCurrentProviderIdSettingKey) ?? string.Empty).Trim();
        var current = providers.FirstOrDefault(x =>
            string.Equals(x.Id, currentProviderId, StringComparison.OrdinalIgnoreCase))
            ?? providers.FirstOrDefault();

        var resolvedApiBase = !string.IsNullOrWhiteSpace(explicitApiBase)
            ? explicitApiBase
            : (!string.IsNullOrWhiteSpace(current?.ApiBase) ? current.ApiBase : settingsApiBase);
        var resolvedApiKey = !string.IsNullOrWhiteSpace(explicitApiKey)
            ? explicitApiKey
            : (!string.IsNullOrWhiteSpace(current?.ApiKey) ? current.ApiKey : settingsApiKey);

        if (string.IsNullOrWhiteSpace(resolvedApiBase)) resolvedApiBase = DefaultModelApiBase;
        if (string.IsNullOrWhiteSpace(resolvedApiKey)) resolvedApiKey = DefaultModelApiKey;
        return (resolvedApiBase, resolvedApiKey);
    }

    private (string ApiBase, string ApiKey) ResolveImageModelConnection(string? apiBase, string? apiKey)
    {
        var explicitApiBase = (apiBase ?? string.Empty).Trim();
        var explicitApiKey = (apiKey ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(explicitApiBase) && !string.IsNullOrWhiteSpace(explicitApiKey))
        {
            return (explicitApiBase, explicitApiKey);
        }

        var settingsApiBase = (_appSettingRepository.Get(ModelImageApiBaseSettingKey) ?? string.Empty).Trim();
        var settingsApiKey = (_appSettingRepository.Get(ModelImageApiKeySettingKey) ?? string.Empty).Trim();
        var providers = ParseModelProviders(_appSettingRepository.Get(ModelImageProvidersSettingKey));
        var currentProviderId = (_appSettingRepository.Get(ModelImageCurrentProviderIdSettingKey) ?? string.Empty).Trim();
        var current = providers.FirstOrDefault(x =>
            string.Equals(x.Id, currentProviderId, StringComparison.OrdinalIgnoreCase))
            ?? providers.FirstOrDefault();

        var resolvedApiBase = !string.IsNullOrWhiteSpace(explicitApiBase)
            ? explicitApiBase
            : (!string.IsNullOrWhiteSpace(current?.ApiBase) ? current.ApiBase : settingsApiBase);
        var resolvedApiKey = !string.IsNullOrWhiteSpace(explicitApiKey)
            ? explicitApiKey
            : (!string.IsNullOrWhiteSpace(current?.ApiKey) ? current.ApiKey : settingsApiKey);

        if (string.IsNullOrWhiteSpace(resolvedApiBase)) resolvedApiBase = DefaultModelApiBase;
        if (string.IsNullOrWhiteSpace(resolvedApiKey)) resolvedApiKey = DefaultModelApiKey;
        return (resolvedApiBase, resolvedApiKey);
    }

    public async Task<object> LoadProductsAsync(ProductListWebRequest request)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var limit = request.Limit is > 0 ? request.Limit.Value : 50;
        var offerIds = SplitIds(request.OfferIds);
        var productIds = SplitIds(request.ProductIds);

        var filter = new ProductListFilter
        {
            OfferId = offerIds.Count == 0 ? null : offerIds,
            ProductId = productIds.Count == 0 ? null : productIds,
            Visibility = "ALL"
        };

        var requestBody = new ProductListRequest
        {
            Filter = filter,
            LastId = string.IsNullOrWhiteSpace(request.LastId) ? string.Empty : request.LastId,
            Limit = limit
        };

        var json = JsonSerializer.Serialize(requestBody, JsonOptions);
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/list");
        message.Headers.Add("Client-Id", account.SellerId);
        message.Headers.Add("Api-Key", account.ApiKey);
        message.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await SendOzonRequestAsync(message);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(responseText);
        }

        var data = JsonSerializer.Deserialize<ProductListResponse>(responseText, JsonOptions);
        var items = data?.Result?.Items ?? new List<ProductListItemDto>();
        return new
        {
            items,
            lastId = data?.Result?.LastId ?? "-",
            total = data?.Result?.Total
        };
    }

    public async Task<object> LoadOrdersAsync(OrderListWebRequest request)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var limit = request.Limit is > 0 ? request.Limit.Value : 50;
        var offset = request.Offset is >= 0 ? request.Offset.Value : 0;

        var since = ParseDateOrDefault(request.Since, DateTime.Today.AddDays(-7));
        var to = ParseDateOrDefault(request.To, DateTime.Today).AddDays(1).AddSeconds(-1);

        var statuses = SplitIds(request.Statuses);

        var requestBody = new PostingFbsListRequest
        {
            Filter = new PostingFbsListFilter
            {
                Since = FormatUtcDate(since),
                To = FormatUtcDate(to),
                Status = statuses.Count == 0 ? null : statuses
            },
            Limit = limit,
            Offset = offset,
            With = new PostingFbsListWith
            {
                AnalyticsData = true,
                FinancialData = true
            }
        };

        var json = JsonSerializer.Serialize(requestBody, JsonOptions);
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/posting/fbs/list");
        message.Headers.Add("Client-Id", account.SellerId);
        message.Headers.Add("Api-Key", account.ApiKey);
        message.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await SendOzonRequestAsync(message);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(responseText);
        }

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(responseText) ? "{}" : responseText);
        var root = doc.RootElement;
        JsonElement postings = default;
        if (TryGetProperty(root, "result", out var result)
            && TryGetProperty(result, "postings", out var postingsElement)
            && postingsElement.ValueKind == JsonValueKind.Array)
        {
            postings = postingsElement.Clone();
        }
        else if (TryGetProperty(root, "postings", out var rootPostings) && rootPostings.ValueKind == JsonValueKind.Array)
        {
            postings = rootPostings.Clone();
        }
        else
        {
            postings = JsonDocument.Parse("[]").RootElement.Clone();
        }

        return new
        {
            items = postings
        };
    }

    public async Task<JsonNode?> LoadCategoryTreeAsync(bool forceRefresh)
    {
        var sqlTree = _localCacheRepository.BuildCategoryTreeDocument();
        if (!forceRefresh && sqlTree is not null)
        {
            return sqlTree;
        }

        try
        {
            var fetched = await FetchAndCacheCategoryTreeAsync();
            if (fetched is not null)
            {
                try { SyncCategoryTreeToSql(fetched); } catch { }
            }
            return _localCacheRepository.BuildCategoryTreeDocument() ?? fetched;
        }
        catch
        {
            return _localCacheRepository.BuildCategoryTreeDocument();
        }
    }

    public async Task WarmupCategoryTreeCacheAsync()
    {
        if (_localCacheRepository.BuildCategoryTreeDocument() is not null)
        {
            return;
        }

        try
        {
            var tree = await FetchAndCacheCategoryTreeAsync();
            if (tree is not null)
            {
                try { SyncCategoryTreeToSql(tree); } catch { }
            }
        }
        catch
        {
            // keep startup resilient; runtime calls can retry and/or use cached SQL.
        }
    }

    public object GetCategoryCatalogInitStatus()
    {
        lock (_catalogInitLock)
        {
            return _catalogInitState.ToDto();
        }
    }

    public object GetCatalogWarehouseSyncStatus()
    {
        lock (_catalogWarehouseSyncLock)
        {
            return _catalogWarehouseSyncState.ToDto();
        }
    }

    public object GetCatalogWarehouseStats()
    {
        return _localCacheRepository.GetWarehouseStats();
    }

    public object CleanDirtyAttributeZhMappings()
    {
        EnsureNoDataMaintenanceTaskRunning();
        var result = _localCacheRepository.CleanDirtyAttributeZhMappings();
        return new
        {
            dirtyAttributeCount = result.DirtyAttributeCount,
            attributeMapDeleted = result.AttributeMapDeleted,
            attributeZhCleared = result.AttributeZhCleared,
            categoryAttributeZhCleared = result.CategoryAttributeZhCleared,
            localTranslationDeleted = result.LocalTranslationDeleted,
            message = $"已清洗脏属性中文映射：属性ID {result.DirtyAttributeCount} 个，映射 {result.AttributeMapDeleted} 条，属性表 {result.AttributeZhCleared} 条，类目属性表 {result.CategoryAttributeZhCleared} 条，本地翻译词条 {result.LocalTranslationDeleted} 条。"
        };
    }

    public async Task<object> DiagnoseCatalogAttributeValuesEndpointAsync()
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var sample = FindCatalogAttributeValuesDiagnosticSample();
        if (sample is null)
        {
            throw new InvalidOperationException("diagnostic_sample_not_found");
        }

        var body = new JsonObject
        {
            ["description_category_id"] = sample.Value.CategoryId,
            ["type_id"] = sample.Value.TypeId,
            ["attribute_id"] = sample.Value.AttributeId,
            ["language"] = "DEFAULT",
            ["limit"] = 20,
            ["last_value_id"] = 0
        };

        using var response = await PostAttributeValuesAsync(account, body.ToJsonString());
        var raw = await response.Content.ReadAsStringAsync();
        return new
        {
            ok = response.IsSuccessStatusCode,
            statusCode = (int)response.StatusCode,
            sample = new
            {
                sample.Value.CategoryId,
                sample.Value.TypeId,
                sample.Value.AttributeId,
                sample.Value.AttributeName,
                sample.Value.Path
            },
            requestBody = body.ToJsonString(),
            responseSnippet = raw.Length > 1200 ? raw[..1200] : raw
        };
    }

    public object StartCatalogWarehouseSync()
    {
        lock (_catalogWarehouseSyncLock)
        {
            if (_catalogWarehouseSyncState.Running)
            {
                return _catalogWarehouseSyncState.ToDto();
            }

            _catalogWarehouseSyncState = CatalogWarehouseSyncState.Starting();
            _catalogWarehouseSyncTask = Task.Run(BuildCatalogWarehouseAsync);
            return _catalogWarehouseSyncState.ToDto();
        }
    }

    public object RestartCatalogWarehouseValueSync()
    {
        lock (_catalogWarehouseSyncLock)
        {
            if (_catalogWarehouseSyncState.Running)
            {
                return _catalogWarehouseSyncState.ToDto();
            }

            _localCacheRepository.ResetCatalogWarehouseValueSyncPhase();
            _appSettingRepository.Set("ozon.catalog.warehouse.step4.watermark", string.Empty);
            _catalogWarehouseSyncState = CatalogWarehouseSyncState.Starting() with
            {
                Message = "Value sync reset. Starting STEP 3 rerun..."
            };
            _catalogWarehouseSyncTask = Task.Run(BuildCatalogWarehouseAsync);
            return _catalogWarehouseSyncState.ToDto();
        }
    }

    private (long CategoryId, long TypeId, long AttributeId, string AttributeName, string Path)? FindCatalogAttributeValuesDiagnosticSample()
    {
        foreach (var row in _localCacheRepository.GetLeafTypesForWarehouseSync(false))
        {
            var attrs = _localCacheRepository.GetDictionaryLikeAttributesByType(row.TypeId);
            var attr = attrs.FirstOrDefault(x => x.AttributeId > 0 && !ShouldSkipAttributeValueSync(x.AttributeId, x.Name, x.IsDictionary));
            if (attr.AttributeId > 0)
            {
                return (row.CategoryId, row.TypeId, attr.AttributeId, attr.Name, row.Path);
            }
        }

        var fallback = _localCacheRepository.GetFirstLeafTypeForWarehouseSync();
        if (fallback is null)
        {
            return null;
        }

        var fallbackAttrs = _localCacheRepository.GetDictionaryLikeAttributesByType(fallback.Value.TypeId);
        var fallbackAttr = fallbackAttrs.FirstOrDefault(x => x.AttributeId > 0 && !ShouldSkipAttributeValueSync(x.AttributeId, x.Name, x.IsDictionary));
        if (fallbackAttr.AttributeId <= 0)
        {
            return null;
        }

        return (fallback.Value.CategoryId, fallback.Value.TypeId, fallbackAttr.AttributeId, fallbackAttr.Name, fallback.Value.Path);
    }

    public object StartCategoryCatalogInit(bool forceRefresh, bool updateOnly, bool fullCompare = false)
    {
        lock (_catalogInitLock)
        {
            if (_catalogInitState.Running)
            {
                return _catalogInitState.ToDto();
            }
            lock (_attrValuePrewarmLock)
            {
                if (_attrValuePrewarmState.Running)
                {
                    _catalogInitState = CatalogInitState.Idle() with
                    {
                        Message = "属性值预缓存进行中，请稍后再更新类目库。",
                        CompletedAt = DateTimeOffset.UtcNow
                    };
                    return _catalogInitState.ToDto();
                }
            }
            lock (_localZhBackfillLock)
            {
                if (_localZhBackfillState.Running)
                {
                    _catalogInitState = CatalogInitState.Idle() with
                    {
                        Message = "补全缺失中文进行中，请稍后再更新类目库。",
                        CompletedAt = DateTimeOffset.UtcNow
                    };
                    return _catalogInitState.ToDto();
                }
            }

            _catalogInitState = CatalogInitState.Starting(forceRefresh, updateOnly, fullCompare);
            _catalogInitTask = Task.Run(() => BuildCategoryAttrCatalogAsync(forceRefresh, updateOnly, fullCompare));
            return _catalogInitState.ToDto();
        }
    }

    public object GetAttributeValuesPrewarmStatus()
    {
        lock (_attrValuePrewarmLock)
        {
            return _attrValuePrewarmState.ToDto();
        }
    }

    public object StartAttributeValuesPrewarm(bool forceRefresh, bool fullCompare = false)
    {
        lock (_attrValuePrewarmLock)
        {
            if (_attrValuePrewarmState.Running)
            {
                return _attrValuePrewarmState.ToDto();
            }
            lock (_catalogInitLock)
            {
                if (_catalogInitState.Running)
                {
                    _attrValuePrewarmState = AttrValuePrewarmState.Idle() with
                    {
                        Message = "类目库更新进行中，请稍后再进行属性值预缓存。",
                        CompletedAt = DateTimeOffset.UtcNow
                    };
                    return _attrValuePrewarmState.ToDto();
                }
            }
            lock (_localZhBackfillLock)
            {
                if (_localZhBackfillState.Running)
                {
                    _attrValuePrewarmState = AttrValuePrewarmState.Idle() with
                    {
                        Message = "补全缺失中文进行中，请稍后再进行属性值预缓存。",
                        CompletedAt = DateTimeOffset.UtcNow
                    };
                    return _attrValuePrewarmState.ToDto();
                }
            }

            _attrValuePrewarmState = AttrValuePrewarmState.Starting(forceRefresh, fullCompare);
            _attrValuePrewarmTask = Task.Run(() => BuildAttributeValuesCacheAsync(forceRefresh, fullCompare));
            return _attrValuePrewarmState.ToDto();
        }
    }

    public object ClearAttributeValuesCache()
    {
        lock (_attrValueCacheLock)
        {
            var root = new JsonObject
            {
                ["updatedAt"] = DateTimeOffset.UtcNow.ToString("O"),
                ["entries"] = new JsonObject(),
                ["translations"] = new JsonObject()
            };
            _attrValueCache = root;
            SaveAttributeValuesCacheUnsafe(root);
            AttributeValuesNotFoundCache.Clear();
        }

        lock (_attrValuePrewarmLock)
        {
            _attrValuePrewarmState = AttrValuePrewarmState.Idle() with
            {
                Message = "属性值缓存已清空",
                CompletedAt = DateTimeOffset.UtcNow
            };
            return _attrValuePrewarmState.ToDto();
        }
    }

    public object NormalizeLocalTypeAttributeMapping()
    {
        if (_catalogInitState.Running || _attrValuePrewarmState.Running || _localZhBackfillState.Running)
        {
            throw new InvalidOperationException("data_tasks_running");
        }

        var result = _localCacheRepository.NormalizeTypeAttributeMapping();
        return new
        {
            scanned = result.Scanned,
            upserted = result.Upserted,
            deleted = result.Deleted
        };
    }

    public object GetLocalZhBackfillStatus()
    {
        lock (_localZhBackfillLock)
        {
            return _localZhBackfillState.ToDto();
        }
    }

    public object StartLocalZhBackfill()
    {
        lock (_localZhBackfillLock)
        {
            if (_localZhBackfillState.Running)
            {
                return _localZhBackfillState.ToDto();
            }
            if (_catalogInitState.Running)
            {
                _localZhBackfillState = LocalZhBackfillState.Idle() with
                {
                    Message = "类目库正在更新，请稍后再执行补全缺失中文。",
                    CompletedAt = DateTimeOffset.UtcNow
                };
                return _localZhBackfillState.ToDto();
            }
            if (_attrValuePrewarmState.Running)
            {
                _localZhBackfillState = LocalZhBackfillState.Idle() with
                {
                    Message = "属性值预缓存正在进行，请稍后再执行补全缺失中文。",
                    CompletedAt = DateTimeOffset.UtcNow
                };
                return _localZhBackfillState.ToDto();
            }

            _localZhBackfillState = LocalZhBackfillState.Starting();
            _localZhBackfillTask = Task.Run(async () =>
            {
                try
                {
                    var result = await BackfillLocalZhAsync(step => SetLocalZhBackfillState(s => s with { Message = step }));
                    SetLocalZhBackfillState(s => s with
                    {
                        Running = false,
                        Message = $"补全完成：类目/属性 {result.CategoryAndAttributeUpdated}，可选值 {result.OptionValueUpdated}，词条 {result.TranslatedUnique}",
                        CategoryAndAttributeUpdated = result.CategoryAndAttributeUpdated,
                        CategoryTreeUpdated = result.CategoryTreeUpdated,
                        CategoryAttrUpdated = result.CategoryAttrUpdated,
                        OptionValueUpdated = result.OptionValueUpdated,
                        TranslatedUnique = result.TranslatedUnique,
                        CompletedAt = DateTimeOffset.UtcNow
                    });
                }
                catch (Exception ex)
                {
                    SetLocalZhBackfillState(s => s with
                    {
                        Running = false,
                        Message = $"补全失败: {ex.Message}",
                        CompletedAt = DateTimeOffset.UtcNow
                    });
                }
            });
            return _localZhBackfillState.ToDto();
        }
    }

    public async Task<LocalZhBackfillResult> BackfillLocalZhAsync(Action<string>? progress = null)
    {
        progress?.Invoke("Scanning SQL cache for missing zh...");
        var categoryAndAttrUpdated = 0;
        var translatedUnique = 0;

        var modelSettings = (JsonElement)JsonSerializer.SerializeToElement(GetModelSettings());
        var apiBase = modelSettings.GetProperty("apiBase").GetString() ?? DefaultModelApiBase;
        var apiKey = modelSettings.GetProperty("apiKey").GetString() ?? DefaultModelApiKey;
        var model = modelSettings.GetProperty("model").GetString() ?? DefaultModelName;
        var hasModel = !string.IsNullOrWhiteSpace(apiBase) && !string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(model);

        var warmApply = _localCacheRepository.ApplyStoredTranslationsToCategoryAndAttributeZh();
        categoryAndAttrUpdated += warmApply.CategoryUpdated + warmApply.AttributeUpdated;
        progress?.Invoke($"Applied stored zh: category {warmApply.CategoryUpdated}, attribute {warmApply.AttributeUpdated}, map {warmApply.AttributeMapUpserted}");

        var pendingAttributeById = _localCacheRepository.GetMissingAttributeNameByIdTerms();
        var pendingAttributeNameById = pendingAttributeById
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.AttributeId).Distinct().ToList(), StringComparer.Ordinal);
        var pending = _localCacheRepository.GetMissingCategoryTerms()
            .Concat(_localCacheRepository.GetMissingAttributeNameTerms())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        progress?.Invoke($"Pending terms: {pending.Count}");
        if (pending.Count > 0)
        {
            var cachedMap = _localCacheRepository.GetTranslationsBySources(pending);
            if (cachedMap.Count > 0)
            {
                categoryAndAttrUpdated += _localCacheRepository.FillMissingCategoryZh(cachedMap);
                categoryAndAttrUpdated += _localCacheRepository.FillMissingAttributeNameZh(cachedMap);
                var translatedById = new Dictionary<long, string>();
                foreach (var (sourceRaw, zhRaw) in cachedMap)
                {
                    var source = (sourceRaw ?? string.Empty).Trim();
                    var zh = (zhRaw ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
                    if (!pendingAttributeNameById.TryGetValue(source, out var ids)) continue;
                    foreach (var attrId in ids)
                    {
                        if (attrId > 0) translatedById[attrId] = zh;
                    }
                }
                if (translatedById.Count > 0)
                {
                    categoryAndAttrUpdated += _localCacheRepository.FillMissingAttributeNameZhById(translatedById);
                }

                pending = pending.Where(x => !cachedMap.ContainsKey(x)).ToList();
                progress?.Invoke($"Applied cached terms: {cachedMap.Count}, remaining: {pending.Count}");
            }
        }

        if (pending.Count > 0)
        {
            var done = 0;
            foreach (var chunkRaw in Chunk(pending, 25))
            {
                var chunk = chunkRaw
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (chunk.Count == 0) continue;

                if (!hasModel)
                {
                    done += chunk.Count;
                    progress?.Invoke($"Skip model translation (no model config): {done}/{pending.Count}");
                    continue;
                }

                var translatedChunk = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, chunk);
                if (translatedChunk.Count == 0)
                {
                    done += chunk.Count;
                    progress?.Invoke($"Category/Attr translated {done}/{pending.Count}, no output");
                    continue;
                }

                _localCacheRepository.UpsertTranslations(translatedChunk);
                translatedUnique += translatedChunk.Count;
                categoryAndAttrUpdated += _localCacheRepository.FillMissingCategoryZh(translatedChunk);
                categoryAndAttrUpdated += _localCacheRepository.FillMissingAttributeNameZh(translatedChunk);
                var translatedByIdChunk = new Dictionary<long, string>();
                foreach (var (sourceRaw, zhRaw) in translatedChunk)
                {
                    var source = (sourceRaw ?? string.Empty).Trim();
                    var zh = (zhRaw ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
                    if (!pendingAttributeNameById.TryGetValue(source, out var ids)) continue;
                    foreach (var attrId in ids)
                    {
                        if (attrId > 0) translatedByIdChunk[attrId] = zh;
                    }
                }
                if (translatedByIdChunk.Count > 0)
                {
                    categoryAndAttrUpdated += _localCacheRepository.FillMissingAttributeNameZhById(translatedByIdChunk);
                }

                done += chunk.Count;
                progress?.Invoke($"Category/Attr translated {done}/{pending.Count}, saved");
            }
        }

        var warmAfterText = _localCacheRepository.ApplyStoredTranslationsToCategoryAndAttributeZh();
        categoryAndAttrUpdated += warmAfterText.CategoryUpdated + warmAfterText.AttributeUpdated;

        // Backfill missing attribute-id zh for attributes actually used in type/category mappings first.
        progress?.Invoke("Backfilling mapped attribute-id zh...");
        var mappedMissing = _localCacheRepository.GetMissingMappedAttributeNameByIdTerms();
        if (mappedMissing.Count > 0)
        {
            var mappedDone = 0;
            for (var i = 0; i < mappedMissing.Count; i += 80)
            {
                var chunk = mappedMissing.Skip(i).Take(80).ToList();
                var namesBatch = chunk.Select(x => x.Name).ToList();

                var translatedChunk = _localCacheRepository.GetTranslationsBySources(namesBatch);
                if (translatedChunk.Count < namesBatch.Count && hasModel)
                {
                    var missingNames = namesBatch
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(x => x.Trim())
                        .Distinct(StringComparer.Ordinal)
                        .Where(x => !translatedChunk.ContainsKey(x))
                        .ToList();
                    if (missingNames.Count > 0)
                    {
                        var translatedMissing = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, missingNames);
                        if (translatedMissing.Count > 0)
                        {
                            _localCacheRepository.UpsertTranslations(translatedMissing);
                            translatedUnique += translatedMissing.Count;
                            foreach (var (key, value) in translatedMissing)
                            {
                                translatedChunk[key] = value;
                            }
                        }
                    }
                }

                var translatedById = new Dictionary<long, string>();
                foreach (var row in chunk)
                {
                    var src = (row.Name ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(src)) continue;
                    if (!translatedChunk.TryGetValue(src, out var zhRaw)) continue;
                    var zh = (zhRaw ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(zh)) continue;
                    translatedById[row.AttributeId] = zh;
                }

                if (translatedById.Count > 0)
                {
                    categoryAndAttrUpdated += _localCacheRepository.FillMissingAttributeNameZhById(translatedById);
                }

                mappedDone += chunk.Count;
                progress?.Invoke($"Mapped attribute-id zh backfill: {mappedDone}/{mappedMissing.Count}, mapped {translatedById.Count}");
            }
        }

        // Force backfill for missing attribute-id zh with resumable cursor.
        var cursorRaw = (_appSettingRepository.Get(OzonZhBackfillAttrCursorSettingKey) ?? string.Empty).Trim();
        var attrCursor = long.TryParse(cursorRaw, out var parsedCursor) && parsedCursor > 0 ? parsedCursor : 0L;
        const int attrBatchSize = 80;
        while (true)
        {
            var idBatch = _localCacheRepository.GetMissingAttributeNameByIdTermsAfter(attrCursor, attrBatchSize);
            if (idBatch.Count == 0)
            {
                _appSettingRepository.Set(OzonZhBackfillAttrCursorSettingKey, string.Empty);
                break;
            }

            var namesBatch = idBatch.Select(x => x.Name).ToList();

            var translatedChunk = _localCacheRepository.GetTranslationsBySources(namesBatch);
            if (translatedChunk.Count < namesBatch.Count && hasModel)
            {
                var missingNames = namesBatch
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .Where(x => !translatedChunk.ContainsKey(x))
                    .ToList();
                if (missingNames.Count > 0)
                {
                    var translatedMissing = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, missingNames);
                    if (translatedMissing.Count > 0)
                    {
                        _localCacheRepository.UpsertTranslations(translatedMissing);
                        translatedUnique += translatedMissing.Count;
                        foreach (var (key, value) in translatedMissing)
                        {
                            translatedChunk[key] = value;
                        }
                    }
                }
            }

            var translatedById = new Dictionary<long, string>();
            for (var i = 0; i < idBatch.Count; i++)
            {
                var row = idBatch[i];
                var src = (row.Name ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(src)) continue;
                if (!translatedChunk.TryGetValue(src, out var zhRaw)) continue;
                var zh = (zhRaw ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(zh)) continue;
                translatedById[row.AttributeId] = zh;
            }
            if (translatedById.Count > 0)
            {
                categoryAndAttrUpdated += _localCacheRepository.FillMissingAttributeNameZhById(translatedById);
            }

            attrCursor = idBatch[^1].AttributeId;
            _appSettingRepository.Set(OzonZhBackfillAttrCursorSettingKey, attrCursor.ToString());
            progress?.Invoke($"AttributeId zh backfill: cursor {attrCursor}, batch {idBatch.Count}, mapped {translatedById.Count}");
        }

        var warmAfterId = _localCacheRepository.ApplyStoredTranslationsToCategoryAndAttributeZh();
        categoryAndAttrUpdated += warmAfterId.CategoryUpdated + warmAfterId.AttributeUpdated;

        progress?.Invoke("Backfilling option value zh...");
        var optionUpdated = await BackfillMissingAttributeValueTranslationsAsync(step => progress?.Invoke($"Option zh progress: {step}"));
        return new LocalZhBackfillResult(
            categoryAndAttrUpdated,
            0,
            categoryAndAttrUpdated,
            optionUpdated,
            translatedUnique);
    }

    private void EnsureNoDataMaintenanceTaskRunning()
    {
        lock (_catalogWarehouseSyncLock)
        {
            if (_catalogWarehouseSyncState.Running)
            {
                throw new InvalidOperationException("类目结构同步进行中，请稍后再清洗。");
            }
        }

        lock (_localZhBackfillLock)
        {
            if (_localZhBackfillState.Running)
            {
                throw new InvalidOperationException("本地中文翻译进行中，请稍后再清洗。");
            }
        }

        lock (_catalogInitLock)
        {
            if (_catalogInitState.Running)
            {
                throw new InvalidOperationException("类目初始化任务进行中，请稍后再清洗。");
            }
        }

        lock (_attrValuePrewarmLock)
        {
            if (_attrValuePrewarmState.Running)
            {
                throw new InvalidOperationException("属性值预缓存进行中，请稍后再清洗。");
            }
        }
    }

    public object GetLocalTranslationMap()
    {
        return new { items = _localCacheRepository.GetAllTranslations() };
    }

    public async Task<object> LoadLocalCategoryAttributesAsync(string categoryId, string? typeId)
    {
        var category = TryParseLong(categoryId);
        if (category <= 0)
        {
            return new { items = Array.Empty<object>(), source = "local", found = false };
        }

        var type = string.IsNullOrWhiteSpace(typeId) ? 0 : TryParseLong(typeId);
        try
        {
            if (type > 0)
            {
                var warehouseItems = _localCacheRepository.GetTypeAttributesWithValues(type);
                if (warehouseItems.Count > 0)
                {
                    return new { items = warehouseItems, source = "sql-v2", found = true };
                }
            }

            var sqlItems = _localCacheRepository.GetCategoryAttributes(category, type);
            if (sqlItems.Count == 0 && type != 0)
            {
                sqlItems = _localCacheRepository.GetCategoryAttributes(category, 0);
            }
            if (sqlItems.Count > 0)
            {
                foreach (var item in sqlItems)
                {
                    var id = Convert.ToInt64(item["id"] ?? 0L);
                    var isDict = Convert.ToBoolean(item["isDictionary"] ?? false);
                    var isCol = Convert.ToBoolean(item["isCollection"] ?? false);
                    if (!isDict && !isCol) continue;
                    var values = _localCacheRepository.GetAttributeValues(id)
                        .Select(v => (object)new { id = v.ValueId, value = v.Value, zh = v.Zh })
                        .ToList();
                    item["values"] = values;
                }
                return new { items = sqlItems, source = "sql", found = true };
            }
        }
        catch
        {
            // fallback to legacy document cache
        }

        if (!CacheExists(CategoryAttrCatalogCachePath))
        {
            return new { items = Array.Empty<object>(), source = "local", found = false };
        }

        try
        {
            var raw = await ReadTextWithRetryAsync(CategoryAttrCatalogCachePath, Encoding.UTF8);
            var node = JsonNode.Parse(raw) as JsonObject;
            var entries = node?["entries"] as JsonObject;
            if (entries is null)
            {
                return new { items = Array.Empty<object>(), source = "local", found = false };
            }

            var key = $"{category}:{type}";
            var fallbackKey = $"{category}:0";
            var entry = entries[key] as JsonObject ?? entries[fallbackKey] as JsonObject;
            var attrs = entry?["attributes"] as JsonArray;
            var generatedAt = node?["generatedAt"]?.GetValue<string>();
            return new
            {
                items = attrs ?? new JsonArray(),
                source = "local",
                found = attrs is not null,
                generatedAt
            };
        }
        catch
        {
            return new { items = Array.Empty<object>(), source = "local", found = false };
        }
    }

    public async Task<object> RecommendCategoryLeafAsync(
        string? title,
        string? description,
        IReadOnlyList<string>? tags,
        string? apiBase,
        string? apiKey,
        string? model)
    {
        var tree = await LoadCategoryTreeAsync(false) ?? throw new InvalidOperationException("category_tree_not_ready");
        var roots = ParseCategoryRoots(tree);
        if (roots.Count == 0)
        {
            throw new InvalidOperationException("category_tree_empty");
        }

        var modelSettings = (JsonElement)JsonSerializer.SerializeToElement(GetModelSettings());
        var resolvedApiBase = string.IsNullOrWhiteSpace(apiBase)
            ? modelSettings.GetProperty("apiBase").GetString() ?? DefaultModelApiBase
            : apiBase.Trim();
        var resolvedApiKey = string.IsNullOrWhiteSpace(apiKey)
            ? modelSettings.GetProperty("apiKey").GetString() ?? DefaultModelApiKey
            : apiKey.Trim();
        var resolvedModel = string.IsNullOrWhiteSpace(model)
            ? modelSettings.GetProperty("model").GetString() ?? DefaultModelName
            : model.Trim();

        var tagsText = tags is null ? string.Empty : string.Join(", ", tags.Where(x => !string.IsNullOrWhiteSpace(x)).Take(12));
        var productText =
            $"标题: {title ?? string.Empty}\n" +
            $"描述: {description ?? string.Empty}\n" +
            $"标签: {tagsText}";

        var level1 = await SelectBestCategoryNodeAsync(
            resolvedApiBase,
            resolvedApiKey,
            resolvedModel,
            "一级类目",
            roots,
            productText,
            Array.Empty<string>());

        var level2Candidates = level1.CategoryChildren.Count > 0
            ? level1.CategoryChildren
            : roots;
        var level2 = await SelectBestCategoryNodeAsync(
            resolvedApiBase,
            resolvedApiKey,
            resolvedModel,
            "二级类目",
            level2Candidates,
            productText,
            new[] { level1.Name });

        var typeCandidates = CollectTypeLeaves(level2);
        if (typeCandidates.Count == 0)
        {
            typeCandidates = CollectTypeLeaves(level1);
        }
        if (typeCandidates.Count == 0)
        {
            throw new InvalidOperationException("type_leaf_not_found");
        }

        var type = await SelectBestTypeNodeAsync(
            resolvedApiBase,
            resolvedApiKey,
            resolvedModel,
            typeCandidates,
            productText,
            new[] { level1.Name, level2.Name });

        var categoryPathRu = string.Join(" / ", new[] { level1.Name, level2.Name, type.Name }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return new
        {
            descriptionCategoryId = level2.Id,
            typeId = type.Id,
            categoryPathRu,
            level1Name = level1.Name,
            level2Name = level2.Name,
            typeName = type.Name
        };
    }

    public async Task<Dictionary<string, string>> TranslateCategoryNamesAsync(IReadOnlyList<string> names)
        => await TranslateCategoryNamesAsync(names, null);

    public async Task<Dictionary<string, string>> TranslateCategoryNamesAsync(IReadOnlyList<string> names, Action<string>? progress)
    {
        var result = names.ToDictionary(name => name, name => name, StringComparer.Ordinal);
        var settings = (JsonElement)JsonSerializer.SerializeToElement(GetModelSettings());
        var apiBase = settings.GetProperty("apiBase").GetString() ?? DefaultModelApiBase;
        var apiKey = settings.GetProperty("apiKey").GetString() ?? DefaultModelApiKey;
        var model = settings.GetProperty("model").GetString() ?? DefaultModelName;

        if (string.IsNullOrWhiteSpace(apiBase) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
        {
            return result;
        }

        var done = 0;
        foreach (var chunk in Chunk(names, 25))
        {
            progress?.Invoke($"翻译 {done}/{names.Count}");
            var translated = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, chunk);
            foreach (var (key, value) in translated)
            {
                result[key] = string.IsNullOrWhiteSpace(value) ? key : value.Trim();
            }
            done += chunk.Count;
            progress?.Invoke($"翻译 {done}/{names.Count}");
        }

        return result;
    }

    public async Task<object> LoadCategoryAttributesAsync(string categoryId, string? typeId)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var blockedIds = GetBlockedAttributeIdSet();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/description-category/attribute");
        request.Headers.Add("Client-Id", account.SellerId);
        request.Headers.Add("Api-Key", account.ApiKey);

        var body = new Dictionary<string, object?>
        {
            ["description_category_id"] = TryParseLong(categoryId),
            ["language"] = "DEFAULT"
        };
        if (!string.IsNullOrWhiteSpace(typeId))
        {
            body["type_id"] = TryParseLong(typeId);
        }

        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await SendOzonRequestAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(responseText);
        }

        var items = new List<object>();
        using var doc = JsonDocument.Parse(responseText);
        var root = doc.RootElement;
        var list = root;
        if (TryGetProperty(root, "result", out var result))
        {
            list = result;
        }

        if (list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                var idNum = TryParseLong(GetString(item, "id"));
                if (idNum > 0 && blockedIds.Contains(idNum)) continue;
                items.Add(new
                {
                    id = GetString(item, "id"),
                    name = GetString(item, "name"),
                    isRequired = GetBool(item, "is_required") || GetBool(item, "required"),
                    isCollection = GetBool(item, "is_collection"),
                    dictionaryId = GetString(item, "dictionary_id")
                });
            }
        }

        return new { items };
    }

    public async Task<List<object>> LoadCategoryAttributesWithValuesAsync(string categoryId, string? typeId, int valuesLimit = 30, bool includeValues = true)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var parsedCategoryId = TryParseLong(categoryId);
        var parsedTypeId = string.IsNullOrWhiteSpace(typeId) ? (long?)null : TryParseLong(typeId);
        var defs = await LoadCategoryAttributeDefsAsync(account, parsedCategoryId, parsedTypeId);
        var output = new List<object>();

        foreach (var def in defs.OrderByDescending(x => x.IsRequired).ThenBy(x => x.Name))
        {
            List<object> values = new();
            if (includeValues && (def.IsDictionary || def.IsCollection))
            {
                var dictionaryValues = await LoadAttributeValuesAsync(
                    account,
                    parsedCategoryId,
                    parsedTypeId,
                    def.Id);
                PersistResolvedAttributeValues(parsedTypeId, def.Id, dictionaryValues);
                values = dictionaryValues
                    .Take(Math.Max(1, valuesLimit))
                    .Select(v => (object)new { id = v.Id, value = v.Value, zh = v.Zh })
                    .ToList();
            }

            output.Add(new
            {
                id = def.Id,
                name = def.Name,
                isRequired = def.IsRequired,
                isCollection = def.IsCollection,
                isDictionary = def.IsDictionary,
                values
            });
        }

        return output;
    }

    public async Task<List<object>> LoadAttributeValuesForEditorAsync(string categoryId, string? typeId, string attributeId, bool forceRefresh = false)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var parsedCategoryId = TryParseLong(categoryId);
        var parsedTypeId = string.IsNullOrWhiteSpace(typeId) ? (long?)null : TryParseLong(typeId);
        var parsedAttrId = TryParseLong(attributeId);
        if (parsedCategoryId <= 0 || parsedAttrId <= 0) return new List<object>();

        var values = await LoadAttributeValuesAsync(account, parsedCategoryId, parsedTypeId, parsedAttrId, forceRefresh);
        PersistResolvedAttributeValues(parsedTypeId, parsedAttrId, values);
        return values.Select(v => (object)new { id = v.Id, value = v.Value, zh = v.Zh }).ToList();
    }

    public async Task<List<ResolvedCategoryAttributeDef>> ResolveCategoryAttributeDefinitionsAsync(long categoryId, long? typeId)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var defs = await LoadCategoryAttributeDefsAsync(account, categoryId, typeId);
        return defs
            .Where(x => x.Id > 0 && !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => x.Id)
            .Select(g =>
            {
                var first = g.First();
                return new ResolvedCategoryAttributeDef(
                    first.Id,
                    first.Name,
                    g.Any(x => x.IsRequired),
                    g.Any(x => x.IsCollection),
                    g.Any(x => x.IsDictionary));
            })
            .OrderByDescending(x => x.IsRequired)
            .ThenBy(x => x.Name)
            .ToList();
    }

    public async Task<List<ResolvedDictionaryValue>> ResolveAttributeValuesAsync(long categoryId, long? typeId, long attributeId, bool forceRefresh = false)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var values = await LoadAttributeValuesAsync(account, categoryId, typeId, attributeId, forceRefresh);
        PersistResolvedAttributeValues(typeId, attributeId, values);
        return values
            .Where(x => x.Id > 0 && !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => new ResolvedDictionaryValue(x.Id, x.Value, x.Zh))
            .ToList();
    }

    private void PersistResolvedAttributeValues(long? typeId, long attributeId, IReadOnlyList<DictionaryValueDef> values)
    {
        if (!typeId.HasValue || typeId.Value <= 0 || attributeId <= 0 || values.Count == 0) return;

        var tuples = values
            .Where(v => v.Id > 0 && !string.IsNullOrWhiteSpace(v.Value))
            .Select(v => (v.Id, v.Value, string.IsNullOrWhiteSpace(v.Zh) ? null : v.Zh))
            .ToList();
        if (tuples.Count == 0) return;

        _localCacheRepository.UpsertAttributeValuesPool(attributeId, tuples);
        _localCacheRepository.ReplaceCategoryAttributeValueLimits(typeId.Value, attributeId, tuples.Select(x => x.Id).ToHashSet());
    }

    private void TryRecordDraftTypeFeedback(string draftId, JsonObject root)
    {
        if (string.IsNullOrWhiteSpace(draftId) || root is null) return;

        var ozonItem = root["ozon_item"] as JsonObject;
        var categoryId = (ozonItem is null ? null : ReadJsonLong(ozonItem, "description_category_id"))
            ?? ReadJsonLong(root, "description_category_id");
        var typeId = (ozonItem is null ? null : ReadJsonLong(ozonItem, "type_id"))
            ?? ReadJsonLong(root, "type_id");
        if (!categoryId.HasValue || categoryId.Value <= 0 || !typeId.HasValue || typeId.Value <= 0)
        {
            return;
        }

        var collected = root["collected_1688"] as JsonObject
            ?? root["raw_1688"] as JsonObject;
        var breadcrumb = collected?["category_breadcrumb"] as JsonArray;
        var breadcrumbText = breadcrumb is null
            ? string.Empty
            : string.Join(" / ", breadcrumb
                .Select(x => x?.GetValue<string>()?.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x)));
        var tagsNode = root["tags_zh"] as JsonArray
            ?? root["tags"] as JsonArray
            ?? root["tags_ru"] as JsonArray;
        var tagsText = tagsNode is null
            ? string.Empty
            : string.Join(" ", tagsNode
                .Select(x => x?.GetValue<string>()?.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x)));

        _localCacheRepository.UpsertDraftTypeFeedback(
            draftId,
            categoryId.Value,
            typeId.Value,
            FirstNonEmpty(
                ReadJsonString(root, "title_zh"),
                ReadJsonString(root, "title"),
                collected is null ? null : ReadJsonString(collected, "title")),
            FirstNonEmpty(
                ReadJsonString(root, "description_zh"),
                ReadJsonString(root, "description"),
                collected is null ? null : ReadJsonString(collected, "detail_text")),
            tagsText,
            breadcrumbText);
    }

    public async Task<object> AutoFillRequiredAttributesAsync(
        long descriptionCategoryId,
        long? typeId,
        string? modelName,
        string? title,
        string? description,
        IReadOnlyList<string>? tags,
        JsonElement? attributes,
        string? apiBase,
        string? apiKey,
        string? model)
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        var defs = await LoadCategoryAttributeDefsAsync(account, descriptionCategoryId, typeId);
        var required = defs.Where(x => x.IsRequired).ToList();
        var blockedIds = GetBlockedAttributeIdSet();

        var attrs = new JsonArray();
        if (attributes.HasValue)
        {
            try
            {
                var node = JsonNode.Parse(attributes.Value.GetRawText());
                if (node is JsonArray arr)
                {
                    attrs = NormalizeExternalAttributes(arr);
                }
            }
            catch
            {
                // ignore invalid attributes payload
            }
        }
        attrs = FilterAttributes(attrs, blockedIds, removeEmpty: false);

        var fallbackModel = FirstNonEmpty(modelName, title, "default_model");
        UpsertAttributeString(attrs, 9048, fallbackModel);

        var tagLine = BuildHashtagLine(tags ?? Array.Empty<string>());
        if (!string.IsNullOrWhiteSpace(tagLine))
        {
            UpsertAttributeString(attrs, 23171, tagLine);
        }

        var summaryText = FirstNonEmpty(description, title);
        if (!string.IsNullOrWhiteSpace(summaryText))
        {
            UpsertKnownSummaryAttributes(attrs, defs, summaryText, title ?? string.Empty);
        }

        foreach (var def in required)
        {
            if (HasNonEmptyAttributeValue(attrs, def.Id)) continue;
            if (def.IsDictionary)
            {
                var values = await LoadAttributeValuesAsync(account, descriptionCategoryId, typeId, def.Id);
                if (values.Count == 0) continue;
                var picked = PickDictionaryValue(def, values, title, description, tags);
                if (picked is null) continue;
                UpsertAttributeDictionaryValue(attrs, def.Id, picked.Id, picked.Value);
            }
            else if (def.Id == 9048)
            {
                UpsertAttributeString(attrs, def.Id, fallbackModel);
            }
            else if (def.Id == 23171 && !string.IsNullOrWhiteSpace(tagLine))
            {
                UpsertAttributeString(attrs, def.Id, tagLine);
            }
        }

        var missing = required
            .Where(def => !HasNonEmptyAttributeValue(attrs, def.Id))
            .Select(def => new { id = def.Id, name = def.Name, isDictionary = def.IsDictionary })
            .ToList();

        // Best-effort AI fill for remaining non-dictionary required fields.
        var remainingTextRequired = required
            .Where(def => !def.IsDictionary && !HasNonEmptyAttributeValue(attrs, def.Id))
            .ToList();
        if (remainingTextRequired.Count > 0)
        {
            var settings = (JsonElement)JsonSerializer.SerializeToElement(GetModelSettings());
            var resolvedApiBase = string.IsNullOrWhiteSpace(apiBase) ? settings.GetProperty("apiBase").GetString() : apiBase;
            var resolvedApiKey = string.IsNullOrWhiteSpace(apiKey) ? settings.GetProperty("apiKey").GetString() : apiKey;
            var resolvedModel = string.IsNullOrWhiteSpace(model) ? settings.GetProperty("model").GetString() : model;
            if (!string.IsNullOrWhiteSpace(resolvedApiKey) && !string.IsNullOrWhiteSpace(resolvedModel))
            {
                try
                {
                    var prompt =
                        "你是 Ozon 商品属性补全助手。根据商品信息补全必填文本属性。只输出 JSON：{\"values\":[{\"id\":123,\"value\":\"...\"}]}。\n" +
                        $"商品标题: {title}\n商品描述: {description}\n标签: {string.Join(", ", tags ?? Array.Empty<string>())}\n" +
                        $"待补全属性: {JsonSerializer.Serialize(remainingTextRequired.Select(x => new { id = x.Id, name = x.Name }))}";
                    var raw = await TestModelChatAsync(resolvedApiBase, resolvedApiKey, resolvedModel, prompt);
                    var cleaned = StripMarkdownCodeFence(raw);
                    using var doc = JsonDocument.Parse(cleaned);
                    if (doc.RootElement.TryGetProperty("values", out var valuesElem) && valuesElem.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var row in valuesElem.EnumerateArray())
                        {
                            var idText = GetString(row, "id");
                            var valueText = GetString(row, "value");
                            if (!long.TryParse(idText, out var attrId)) continue;
                            if (string.IsNullOrWhiteSpace(valueText)) continue;
                            UpsertAttributeString(attrs, attrId, valueText);
                        }
                    }
                }
                catch
                {
                    // ignore AI parse/fill errors
                }
            }
        }

        missing = required
            .Where(def => !HasNonEmptyAttributeValue(attrs, def.Id))
            .Select(def => new { id = def.Id, name = def.Name, isDictionary = def.IsDictionary })
            .ToList();

        attrs = FilterAttributes(attrs, blockedIds, removeEmpty: true);
        return new
        {
            requiredTotal = required.Count,
            filled = required.Count - missing.Count,
            missingRequired = missing,
            attributes = attrs
        };
    }
    public IReadOnlyList<DraftItem> ListDrafts(int limit) => _draftRepository.List(limit);

    public DraftItem? GetDraft(string id) => _draftRepository.GetById(id);

    public DraftItem? UpdateDraftPayload(string id, JsonElement payload)
    {
        var json = JsonSerializer.Serialize(payload);
        if (!_draftRepository.UpdatePayload(id, json))
        {
            return null;
        }

        try
        {
            var root = JsonNode.Parse(json) as JsonObject;
            if (root is not null)
            {
                TryRecordDraftTypeFeedback(id, root);
            }
        }
        catch
        {
            // ignore feedback persistence failures
        }

        return _draftRepository.GetById(id);
    }

    public bool DeleteDraft(string id) => _draftRepository.Delete(id);

    public async Task<DraftItem> PublishDraftAsync(string id)
    {
        var draft = _draftRepository.GetById(id) ?? throw new KeyNotFoundException("draft_not_found");
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");

        var root = JsonNode.Parse(draft.PayloadJson) as JsonObject ?? new JsonObject();
        var ozonItem = BuildOzonItemFromPayload(root);
        await NormalizeCategoryTypePairAsync(ozonItem);
        SanitizeDictionaryAttributesForType(ozonItem);
        var normalizedCategoryId = ReadJsonLong(ozonItem, "description_category_id");
        var normalizedTypeId = ReadJsonLong(ozonItem, "type_id");
        if (normalizedCategoryId.HasValue && normalizedCategoryId.Value > 0) root["description_category_id"] = normalizedCategoryId.Value;
        else root.Remove("description_category_id");
        if (normalizedTypeId.HasValue && normalizedTypeId.Value > 0) root["type_id"] = normalizedTypeId.Value;
        else root.Remove("type_id");
        await EnsureSummaryAndThemeAttributesAsync(ozonItem, root, account);
        ApplyGlobalAttributeFilter(ozonItem);
        root["ozon_item"] = ozonItem.DeepClone();
        TryRecordDraftTypeFeedback(id, root);

        var importBody = new JsonObject
        {
            ["items"] = new JsonArray(ozonItem.DeepClone())
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/import");
        request.Headers.Add("Client-Id", account.SellerId);
        request.Headers.Add("Api-Key", account.ApiKey);
        request.Content = new StringContent(importBody.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await SendOzonRequestAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        var taskId = ExtractTaskId(responseText);

        var publishNode = new JsonObject
        {
            ["requested_at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["import_response"] = ParseJsonOrRawNode(responseText),
            ["submitted_item"] = ozonItem.DeepClone()
        };
        if (!string.IsNullOrWhiteSpace(taskId))
        {
            publishNode["task_id"] = taskId;
        }

        publishNode["state"] = response.IsSuccessStatusCode ? "submitted" : "request_failed";
        root["ozon_publish"] = publishNode;

        var payloadJson = root.ToJsonString();
        _draftRepository.UpdatePayload(id, payloadJson);
        _draftRepository.UpdateStatus(id, publishNode["state"]?.GetValue<string>() ?? "submitted");
        return _draftRepository.GetById(id)!;
    }

    public async Task<DraftItem> RefreshDraftPublishStatusAsync(string id)
    {
        var draft = _draftRepository.GetById(id) ?? throw new KeyNotFoundException("draft_not_found");
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");

        var root = JsonNode.Parse(draft.PayloadJson) as JsonObject ?? new JsonObject();
        var publishNode = root["ozon_publish"] as JsonObject ?? new JsonObject();
        var taskId = publishNode["task_id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(taskId))
        {
            throw new InvalidOperationException("task_id_required");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/product/import/info");
        request.Headers.Add("Client-Id", account.SellerId);
        request.Headers.Add("Api-Key", account.ApiKey);
        JsonNode taskIdNode = long.TryParse(taskId, out var taskIdLong)
            ? JsonValue.Create(taskIdLong)!
            : JsonValue.Create(taskId)!;
        var body = new JsonObject { ["task_id"] = taskIdNode };
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await SendOzonRequestAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        publishNode["last_check_at"] = DateTimeOffset.UtcNow.ToString("O");
        publishNode["info_response"] = ParseJsonOrRawNode(responseText);
        publishNode["state"] = response.IsSuccessStatusCode ? "checked" : "request_failed";
        if (publishNode["submitted_item"] is null)
        {
            // Backfill for old records so UI can always inspect what was submitted.
            var submittedItem = BuildOzonItemFromPayload(root);
            ApplyGlobalAttributeFilter(submittedItem);
            publishNode["submitted_item"] = submittedItem;
        }
        root["ozon_publish"] = publishNode;

        var payloadJson = root.ToJsonString();
        _draftRepository.UpdatePayload(id, payloadJson);
        _draftRepository.UpdateStatus(id, publishNode["state"]?.GetValue<string>() ?? "checked");
        return _draftRepository.GetById(id)!;
    }

    public async Task<DraftItem?> RefreshLatestDraftPublishStatusAsync()
    {
        var draft = _draftRepository.List(200)
            .Select(item => new { item, taskId = ExtractTaskIdFromPayload(item.PayloadJson) })
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.taskId));
        if (draft is null)
        {
            return null;
        }

        return await RefreshDraftPublishStatusAsync(draft.item.Id);
    }

    public DraftItem CreateDraftFromIncomingJson(JsonElement request, string defaultSource)
    {
        var source = GetString(request, "source") ?? defaultSource;
        var payload = TryGetProperty(request, "payload", out var payloadElement) ? payloadElement : request;
        var payloadJson = JsonSerializer.Serialize(payload);
        var normalizedPayload = EnsureDraftOfferId(payloadJson);
        return _draftRepository.Create(source, normalizedPayload, "draft");
    }

    public IReadOnlyList<DraftItem> ListDraftRaw(int limit) => _draftRepository.List(limit);

    public DraftItem? GetDraftRaw(string id) => _draftRepository.GetById(id);

    public bool UpdateDraftStatus(string id, string status) => _draftRepository.UpdateStatus(id, status);

    private string EnsureDraftOfferId(string payloadJson)
    {
        try
        {
            var root = JsonNode.Parse(payloadJson) as JsonObject ?? new JsonObject();
            var ozonItem = root["ozon_item"] as JsonObject ?? new JsonObject();
            root["ozon_item"] = ozonItem;

            var current = ExtractOfferId(ozonItem, root);
            if (IsValidOfferId(current))
            {
                return root.ToJsonString();
            }

            var nextId = GetNextOfferId();
            ozonItem["offer_id"] = nextId;
            if (root["offer_id"] is null)
            {
                root["offer_id"] = nextId;
            }

            return root.ToJsonString();
        }
        catch
        {
            return payloadJson;
        }
    }

    private string GetNextOfferId()
    {
        const int start = 10001;
        var max = start - 1;
        foreach (var item in _draftRepository.List(500))
        {
            if (string.IsNullOrWhiteSpace(item.PayloadJson)) continue;
            try
            {
                var root = JsonNode.Parse(item.PayloadJson) as JsonObject;
                if (root is null) continue;
                var ozonItem = root["ozon_item"] as JsonObject;
                var raw = ExtractOfferId(ozonItem, root);
                if (!IsValidOfferId(raw)) continue;
                if (int.TryParse(raw, out var n) && n > max)
                {
                    max = n;
                }
            }
            catch
            {
                // ignore invalid payload
            }
        }

        return (max + 1).ToString();
    }

    private static string? ExtractOfferId(JsonObject? ozonItem, JsonObject root)
    {
        var fromOzon = ozonItem?["offer_id"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(fromOzon)) return fromOzon;
        var fromRoot = root["offer_id"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(fromRoot)) return fromRoot;
        return null;
    }

    private static bool IsValidOfferId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!int.TryParse(value, out var n)) return false;
        return n >= 10000;
    }
    private static string NormalizeModelsEndpoint(string apiBase)
    {
        var baseUrl = (apiBase ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = DefaultModelApiBase.TrimEnd('/');
        }

        if (baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl[..^"/chat/completions".Length]}/models";
        }

        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl}/models";
        }

        return $"{baseUrl}/models";
    }

    private static string NormalizeChatCompletionsEndpoint(string apiBase)
    {
        var baseUrl = (apiBase ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = DefaultModelApiBase.TrimEnd('/');
        }

        if (baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return baseUrl;
        }

        return $"{baseUrl}/chat/completions";
    }

    private static string NormalizeResponsesEndpoint(string apiBase)
    {
        var baseUrl = (apiBase ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = DefaultModelApiBase.TrimEnd('/');
        }

        if (baseUrl.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
        {
            return baseUrl;
        }

        if (baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl[..^"/chat/completions".Length]}/responses";
        }

        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl}/responses";
        }

        return $"{baseUrl}/responses";
    }

    private static string NormalizeImageGenerationsEndpoint(string apiBase)
    {
        var baseUrl = (apiBase ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = DefaultModelApiBase.TrimEnd('/');
        }

        if (baseUrl.EndsWith("/images/generations", StringComparison.OrdinalIgnoreCase))
        {
            return baseUrl;
        }

        if (baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl[..^"/chat/completions".Length]}/images/generations";
        }

        if (baseUrl.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl[..^"/responses".Length]}/images/generations";
        }

        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return $"{baseUrl}/images/generations";
        }

        return $"{baseUrl}/images/generations";
    }

    private static string NormalizeImageSize(string? size)
    {
        var raw = (size ?? string.Empty).Trim();
        return raw switch
        {
            "256x256" => "256x256",
            "512x512" => "512x512",
            "1024x1024" => "1024x1024",
            "1536x1024" => "1536x1024",
            "1024x1536" => "1024x1536",
            _ => "1024x1024"
        };
    }

    private async Task<string> TryTestResponsesAsync(string apiBase, string apiKey, string model, string prompt)
    {
        try
        {
            var endpoint = NormalizeResponsesEndpoint(apiBase);
            var payloads = BuildResponsesPayloads(model, prompt);
            foreach (var payload in payloads)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Add("Authorization", $"Bearer {apiKey}");
                request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
                using var response = await _httpClient.SendAsync(request);
                var raw = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var text = ExtractAssistantText(raw);
                if (!string.IsNullOrWhiteSpace(text) && !LooksLikeEmptyChatCompletion(raw, text))
                {
                    return text;
                }

                if (TryReadJsonOutputText(raw, out var output))
                {
                    return output;
                }
            }
        }
        catch
        {
            // ignore
        }

        return string.Empty;
    }

    private async Task<string> TryTestChatCompletionsFallbackAsync(string endpoint, string apiKey, string model, string prompt)
    {
        var payloads = BuildChatFallbackPayloads(model, prompt);
        foreach (var payload in payloads)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Add("Authorization", $"Bearer {apiKey}");
                request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
                using var response = await _httpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var raw = await response.Content.ReadAsStringAsync();
                var text = ExtractAssistantText(raw);
                if (!string.IsNullOrWhiteSpace(text) && !LooksLikeEmptyChatCompletion(raw, text))
                {
                    return text;
                }
            }
            catch
            {
                // ignore and try next payload
            }
        }

        return string.Empty;
    }

    private static List<JsonObject> BuildResponsesPayloads(string model, string prompt)
    {
        JsonObject BuildTextFormat() => new()
        {
            ["format"] = new JsonObject
            {
                ["type"] = "text"
            }
        };

        JsonArray BuildInputMessage() => new()
        {
            new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "input_text",
                        ["text"] = prompt
                    }
                }
            }
        };

        return new List<JsonObject>
        {
            new JsonObject
            {
                ["model"] = model,
                ["input"] = BuildInputMessage(),
                ["text"] = BuildTextFormat(),
                ["max_output_tokens"] = ModelChatMaxOutputTokens,
                ["store"] = false
            },
            new JsonObject
            {
                ["model"] = model,
                ["input"] = prompt,
                ["text"] = BuildTextFormat(),
                ["max_output_tokens"] = ModelChatMaxOutputTokens,
                ["store"] = false
            },
            new JsonObject
            {
                ["model"] = model,
                ["input"] = BuildInputMessage(),
                ["max_output_tokens"] = ModelChatMaxOutputTokens,
                ["store"] = false
            },
            new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = prompt
                    }
                },
                ["max_tokens"] = ModelChatMaxOutputTokens,
                ["response_format"] = new JsonObject
                {
                    ["type"] = "text"
                }
            }
        };
    }

    private static string ExtractAssistantText(string raw)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
        var root = doc.RootElement;

        if (TryExtractChatCompletionText(root, out var chatText))
        {
            return chatText;
        }

        if (TryExtractResponsesText(root, out var responsesText))
        {
            return responsesText;
        }

        if (root.TryGetProperty("text", out var textElem) && textElem.ValueKind == JsonValueKind.String)
        {
            return textElem.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static bool TryExtractImageResult(string raw, out string imageUrl)
    {
        imageUrl = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
            var root = doc.RootElement;

            if (root.TryGetProperty("data", out var dataElem)
                && dataElem.ValueKind == JsonValueKind.Array
                && dataElem.GetArrayLength() > 0)
            {
                var first = dataElem[0];
                if (first.TryGetProperty("url", out var urlElem)
                    && urlElem.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(urlElem.GetString()))
                {
                    imageUrl = urlElem.GetString()!;
                    return true;
                }
                if (first.TryGetProperty("b64_json", out var b64Elem)
                    && b64Elem.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(b64Elem.GetString()))
                {
                    var b64Raw = b64Elem.GetString()!.Trim();
                    if (b64Raw.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                    {
                        imageUrl = b64Raw;
                    }
                    else
                    {
                        imageUrl = $"data:image/png;base64,{b64Raw}";
                    }
                    return true;
                }
            }

            if (root.TryGetProperty("image_url", out var imageUrlElem)
                && imageUrlElem.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(imageUrlElem.GetString()))
            {
                imageUrl = imageUrlElem.GetString()!;
                return true;
            }

            if (root.TryGetProperty("output", out var outputElem)
                && outputElem.ValueKind == JsonValueKind.Array
                && outputElem.GetArrayLength() > 0)
            {
                foreach (var outputItem in outputElem.EnumerateArray())
                {
                    if (TryExtractImageFromJsonElement(outputItem, out imageUrl))
                    {
                        return true;
                    }
                }
            }

            if (TryExtractImageFromJsonElement(root, out imageUrl))
            {
                return true;
            }
        }
        catch
        {
            // ignored
        }

        return false;
    }

    private static bool TryExtractImageFromJsonElement(JsonElement element, out string imageUrl)
    {
        imageUrl = string.Empty;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (TryGetStringProp(element, "image_url", out imageUrl)
            || TryGetStringProp(element, "url", out imageUrl))
        {
            return true;
        }

        if (TryGetStringProp(element, "b64_json", out var b64)
            || TryGetStringProp(element, "result", out b64)
            || TryGetStringProp(element, "base64", out b64)
            || TryGetStringProp(element, "image_base64", out b64))
        {
            imageUrl = b64.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                ? b64
                : $"data:image/png;base64,{b64}";
            return true;
        }

        if (element.TryGetProperty("content", out var contentElem) && contentElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var content in contentElem.EnumerateArray())
            {
                if (TryExtractImageFromJsonElement(content, out imageUrl))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetStringProp(JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty(name, out var elem) || elem.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = elem.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        value = raw.Trim();
        return true;
    }

    private static bool LooksLikeEmptyChatCompletion(string raw, string extracted)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!ReferenceEquals(raw, extracted) && !raw.Equals(extracted, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.TryGetProperty("message", out var message)
                    && message.ValueKind == JsonValueKind.Object
                    && message.TryGetProperty("content", out var content))
                {
                    return content.ValueKind == JsonValueKind.Null
                        || (content.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(content.GetString()));
                }
            }
        }
        catch
        {
            // ignore
        }

        return false;
    }

    private static bool TryReadJsonOutputText(string raw, out string output)
    {
        output = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
            var root = doc.RootElement;
            if (TryExtractChatCompletionText(root, out var chatText))
            {
                output = chatText;
                return !string.IsNullOrWhiteSpace(output);
            }

            if (TryExtractResponsesText(root, out var responsesText))
            {
                output = responsesText;
                return !string.IsNullOrWhiteSpace(output);
            }

            if (root.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            {
                output = text.GetString() ?? string.Empty;
                return !string.IsNullOrWhiteSpace(output);
            }
        }
        catch
        {
            // ignore
        }

        return false;
    }

    private static bool TryExtractChatCompletionText(JsonElement root, out string text)
    {
        text = string.Empty;
        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return false;
        }

        var first = choices[0];
        if (first.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
        {
            if (TryExtractTextFromContent(message, out text))
            {
                return !string.IsNullOrWhiteSpace(text);
            }
        }

        if (first.TryGetProperty("text", out var legacyText) && legacyText.ValueKind == JsonValueKind.String)
        {
            text = legacyText.GetString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(text);
        }

        return false;
    }

    private static bool TryExtractResponsesText(JsonElement root, out string text)
    {
        text = string.Empty;
        if (root.TryGetProperty("output_text", out var outputText) && outputText.ValueKind == JsonValueKind.String)
        {
            text = outputText.GetString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(text);
        }

        if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var sb = new StringBuilder();
        foreach (var item in output.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryExtractTextFromContent(item, out var itemText))
            {
                if (!string.IsNullOrWhiteSpace(itemText))
                {
                    sb.AppendLine(itemText);
                }
                continue;
            }

            if (item.TryGetProperty("text", out var directText) && directText.ValueKind == JsonValueKind.String)
            {
                var value = directText.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    sb.AppendLine(value);
                }
            }
        }

        text = sb.ToString().Trim();
        return !string.IsNullOrWhiteSpace(text);
    }

    private static bool TryExtractTextFromContent(JsonElement element, out string text)
    {
        text = string.Empty;
        if (element.TryGetProperty("content", out var content))
        {
            if (content.ValueKind == JsonValueKind.String)
            {
                text = content.GetString() ?? string.Empty;
                return !string.IsNullOrWhiteSpace(text);
            }

            if (content.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Object)
                    {
                        if (part.TryGetProperty("text", out var partText) && partText.ValueKind == JsonValueKind.String)
                        {
                            sb.AppendLine(partText.GetString());
                        }
                        else if (part.TryGetProperty("output_text", out var outputText) && outputText.ValueKind == JsonValueKind.String)
                        {
                            sb.AppendLine(outputText.GetString());
                        }
                    }
                }

                text = sb.ToString().Trim();
                return !string.IsNullOrWhiteSpace(text);
            }
        }

        if (element.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
        {
            return TryExtractTextFromContent(message, out text);
        }

        return false;
    }

    private static List<string> ParseModelIds(string raw)
    {
        var models = new HashSet<string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
        var root = doc.RootElement;

        if (root.TryGetProperty("data", out var dataElem) && dataElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataElem.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idElem) && idElem.ValueKind == JsonValueKind.String)
                {
                    var id = idElem.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        models.Add(id.Trim());
                    }
                }
            }
        }

        if (root.TryGetProperty("models", out var modelsElem) && modelsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsElem.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var id = item.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        models.Add(id.Trim());
                    }
                }
                else if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("id", out var idElem)
                    && idElem.ValueKind == JsonValueKind.String)
                {
                    var id = idElem.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        models.Add(id.Trim());
                    }
                }
            }
        }

        return models.OrderBy(static x => x, StringComparer.Ordinal).ToList();
    }

    private static string? TryReadJsonErrorMessage(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var errorElem))
            {
                if (errorElem.ValueKind == JsonValueKind.Object
                    && errorElem.TryGetProperty("message", out var msgElem)
                    && msgElem.ValueKind == JsonValueKind.String)
                {
                    return msgElem.GetString();
                }

                if (errorElem.ValueKind == JsonValueKind.String)
                {
                    return errorElem.GetString();
                }
            }

            if (root.TryGetProperty("message", out var messageElem) && messageElem.ValueKind == JsonValueKind.String)
            {
                return messageElem.GetString();
            }

            if (root.TryGetProperty("detail", out var detailElem) && detailElem.ValueKind == JsonValueKind.String)
            {
                return detailElem.GetString();
            }

            if (root.TryGetProperty("msg", out var msgElem2) && msgElem2.ValueKind == JsonValueKind.String)
            {
                return msgElem2.GetString();
            }
        }
        catch
        {
            // ignore JSON parse errors
        }

        return null;
    }

    private static string BuildHttpErrorSummary(string raw)
    {
        var msg = TryReadJsonErrorMessage(raw);
        if (!string.IsNullOrWhiteSpace(msg))
        {
            return msg.Trim();
        }

        var plain = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(plain))
        {
            return "empty_error_body";
        }

        const int maxLen = 180;
        return plain.Length <= maxLen ? plain : $"{plain[..maxLen]}...";
    }

    private static List<string> SplitIds(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new List<string>();
        }

        return input
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
    }

    private static DateTime ParseDateOrDefault(string? input, DateTime fallback)
        => DateTime.TryParse(input, out var dt) ? dt : fallback;

    private static string FormatUtcDate(DateTime dt)
        => dt.ToUniversalTime().ToString("O");

    private static long TryParseLong(string? value)
        => long.TryParse(value, out var n) ? n : 0L;

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static bool GetBool(JsonElement element, string property)
    {
        if (!TryGetProperty(element, property, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            JsonValueKind.Number => value.TryGetInt32(out var n) && n != 0,
            _ => false
        };
    }

    private static async Task<Dictionary<string, string>> TranslateCategoryNamesChunkAsync(string apiBase, string apiKey, string model, IReadOnlyList<string> names)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        var endpoint = NormalizeChatCompletionsEndpoint(apiBase);
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = "Translate each input label into Simplified Chinese e-commerce wording. Return JSON only. Keep all items. Format: {\"translations\":[{\"index\":0,\"zh\":\"...\"}]} where index maps to input array position."
                },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = JsonSerializer.Serialize(new { labels = names })
                }
            },
            ["temperature"] = 0.1
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("Authorization", $"Bearer {apiKey}");
        request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await new HttpClient().SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            return output;
        }

        var text = ExtractAssistantText(raw);
        if (string.IsNullOrWhiteSpace(text))
        {
            return output;
        }

        var cleaned = StripMarkdownCodeFence(text);
        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            if (!doc.RootElement.TryGetProperty("translations", out var translations)
                || translations.ValueKind != JsonValueKind.Array)
            {
                return output;
            }

            foreach (var item in translations.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var index = item.TryGetProperty("index", out var idxElem) && idxElem.ValueKind == JsonValueKind.Number
                    && idxElem.TryGetInt32(out var idx)
                    ? idx
                    : -1;
                var source = item.TryGetProperty("source", out var sourceElem) && sourceElem.ValueKind == JsonValueKind.String
                    ? sourceElem.GetString()
                    : null;
                var zh = item.TryGetProperty("zh", out var zhElem) && zhElem.ValueKind == JsonValueKind.String
                    ? zhElem.GetString()
                    : null;

                if (index >= 0 && index < names.Count && !string.IsNullOrWhiteSpace(zh))
                {
                    output[names[index].Trim()] = zh.Trim();
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(zh))
                {
                    output[source.Trim()] = zh.Trim();
                }
            }
        }
        catch
        {
            // ignore parse errors
        }

        // Deterministic fallback for high-frequency Ozon terms.
        foreach (var srcRaw in names)
        {
            var src = (srcRaw ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(src))
            {
                continue;
            }

            if (OzonZhGlossary.TryGetValue(src, out var fixedZh) && !string.IsNullOrWhiteSpace(fixedZh))
            {
                if (!output.TryGetValue(src, out var current) || string.IsNullOrWhiteSpace(current) || string.Equals(current.Trim(), src, StringComparison.Ordinal))
                {
                    output[src] = fixedZh.Trim();
                }
            }
        }

        return output;
    }

    private static List<List<string>> Chunk(IReadOnlyList<string> source, int size)
    {
        var result = new List<List<string>>();
        for (var i = 0; i < source.Count; i += size)
        {
            result.Add(source.Skip(i).Take(size).ToList());
        }

        return result;
    }

    private static string StripMarkdownCodeFence(string text)
    {
        var value = text.Trim();
        if (!value.StartsWith("```", StringComparison.Ordinal))
        {
            return value;
        }

        var firstNewLine = value.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return value.Trim('`').Trim();
        }

        var lastFence = value.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence <= firstNewLine)
        {
            return value[(firstNewLine + 1)..].Trim();
        }

        return value[(firstNewLine + 1)..lastFence].Trim();
    }

    private static string? ExtractTaskId(string responseText)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;
            if (TryGetProperty(root, "result", out var result))
            {
                if (TryGetProperty(result, "task_id", out var taskIdElement))
                {
                    return GetJsonElementAsString(taskIdElement);
                }
            }

            if (TryGetProperty(root, "task_id", out var rootTaskId))
            {
                return GetJsonElementAsString(rootTaskId);
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    private static string? ExtractTaskIdFromPayload(string payloadJson)
    {
        try
        {
            var root = JsonNode.Parse(payloadJson) as JsonObject;
            var publish = root?["ozon_publish"] as JsonObject;
            return publish?["task_id"]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    private static string? GetJsonElementAsString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null
        };
    }

    private static JsonObject BuildOzonItemFromPayload(JsonObject root)
    {
        var ozon = root["ozon_item"] as JsonObject ?? new JsonObject();
        var sourceItem = root["item"] as JsonObject ?? new JsonObject();
        var title = FirstNonEmpty(
            ReadJsonString(root, "title_ru"),
            ReadJsonString(root, "name_ru"),
            ReadJsonString(ozon, "name"),
            ReadJsonString(sourceItem, "name"),
            ReadJsonString(root, "title_zh"),
            ReadJsonString(root, "title"),
            ReadJsonString(root, "title_raw"),
            ReadJsonString(root, "name"));
        var description = FirstNonEmpty(
            ReadJsonString(root, "description_ru"),
            ReadJsonString(ozon, "description"),
            ReadJsonString(sourceItem, "description"),
            ReadJsonString(root, "description_zh"),
            ReadJsonString(root, "description"),
            ReadJsonString(root, "description_raw"));
        var modelName = FirstNonEmpty(
            ReadJsonString(ozon, "model_name"),
            ReadJsonString(sourceItem, "model_name"),
            ReadJsonString(root, "model_name"),
            title);
        var offerId = FirstNonEmpty(
            ReadJsonString(ozon, "offer_id"),
            ReadJsonString(sourceItem, "offer_id"),
            ReadJsonString(root, "offer_id"),
            Guid.NewGuid().ToString("N"));
        var price = FirstNonEmpty(
            ReadJsonString(ozon, "price"),
            ReadJsonString(sourceItem, "price"),
            ReadJsonString(root, "price"),
            ReadJsonString(root, "price_raw"),
            "0");
        var currency = FirstNonEmpty(
            ReadJsonString(ozon, "currency_code"),
            ReadJsonString(sourceItem, "currency_code"),
            ReadJsonString(sourceItem, "currency"),
            ReadJsonString(root, "currency_code"),
            "CNY");
        var vat = FirstNonEmpty(ReadJsonString(ozon, "vat"), ReadJsonString(root, "vat"), "0");
        var barcode = FirstNonEmpty(ReadJsonString(ozon, "barcode"), ReadJsonString(sourceItem, "barcode"), ReadJsonString(root, "barcode"));
        // Prefer root values (latest editor selection), then fallback to historical ozon_item/source.
        var categoryId = ReadJsonLong(root, "description_category_id")
            ?? ReadJsonLong(ozon, "description_category_id")
            ?? ReadJsonLong(sourceItem, "description_category_id");
        var typeId = ReadJsonLong(root, "type_id")
            ?? ReadJsonLong(ozon, "type_id")
            ?? ReadJsonLong(sourceItem, "type_id");

        var item = new JsonObject
        {
            ["offer_id"] = offerId,
            ["model_name"] = modelName,
            ["name"] = title,
            ["description"] = description,
            ["price"] = NormalizeOzonPrice(price),
            ["currency_code"] = currency,
            ["vat"] = vat,
            ["depth"] = ReadJsonDouble(ozon, "depth") ?? ReadJsonDouble(sourceItem, "depth") ?? ReadJsonDouble(root, "depth") ?? 20,
            ["width"] = ReadJsonDouble(ozon, "width") ?? ReadJsonDouble(sourceItem, "width") ?? ReadJsonDouble(root, "width") ?? 20,
            ["height"] = ReadJsonDouble(ozon, "height") ?? ReadJsonDouble(sourceItem, "height") ?? ReadJsonDouble(root, "height") ?? 20,
            ["weight"] = ReadJsonDouble(ozon, "weight") ?? ReadJsonDouble(sourceItem, "weight") ?? ReadJsonDouble(root, "weight") ?? 100,
            ["images"] = ResolveImages(ozon, sourceItem, root),
            ["attributes"] = ResolveAttributes(ozon, sourceItem, root)
        };
        EnsureModelNameAttribute(item, modelName);

        if (!string.IsNullOrWhiteSpace(barcode)) item["barcode"] = barcode;
        if (categoryId.HasValue && categoryId.Value > 0) item["description_category_id"] = categoryId.Value;
        if (typeId.HasValue && typeId.Value > 0) item["type_id"] = typeId.Value;
        return item;
    }

    private void SanitizeDictionaryAttributesForType(JsonObject item)
    {
        var typeId = ReadJsonLong(item, "type_id");
        if (!typeId.HasValue || typeId.Value <= 0) return;
        if (item["attributes"] is not JsonArray attrs || attrs.Count == 0) return;

        var removeIndexes = new List<int>();
        for (var i = 0; i < attrs.Count; i++)
        {
            if (attrs[i] is not JsonObject attrObj) continue;
            var attrId = ReadJsonLong(attrObj, "id");
            if (!attrId.HasValue || attrId.Value <= 0) continue;
            if (attrObj["values"] is not JsonArray attrValues || attrValues.Count == 0) continue;

            var allowedRaw = _localCacheRepository.GetTypeAttributeValues(typeId.Value, attrId.Value);
            if (allowedRaw.Count == 0)
            {
                // If current payload carries dictionary ids but local type-bound options are empty,
                // values are likely stale/global mismatches from old cache. Drop this attribute to avoid out_of-range warnings.
                var hasDictionaryId = false;
                foreach (var valueNode in attrValues)
                {
                    if (valueNode is not JsonObject valueObj) continue;
                    var dictId = ReadJsonLong(valueObj, "dictionary_value_id");
                    if (dictId.HasValue && dictId.Value > 0)
                    {
                        hasDictionaryId = true;
                        break;
                    }
                }
                if (hasDictionaryId)
                {
                    removeIndexes.Add(i);
                }
                continue;
            }

            var byId = new Dictionary<long, string>();
            var byText = new Dictionary<string, (long Id, string Value)>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in allowedRaw)
            {
                var node = JsonSerializer.SerializeToNode(row, JsonOptions) as JsonObject;
                if (node is null) continue;
                var valueId = ReadJsonLong(node, "id", "valueId");
                var valueText = ReadJsonString(node, "value");
                if (!valueId.HasValue || valueId.Value <= 0 || string.IsNullOrWhiteSpace(valueText)) continue;
                var text = valueText.Trim();
                byId[valueId.Value] = text;
                var key = NormalizeLookupText(text);
                if (!string.IsNullOrWhiteSpace(key) && !byText.ContainsKey(key))
                {
                    byText[key] = (valueId.Value, text);
                }
            }
            if (byId.Count == 0) continue;

            var fixedValues = new JsonArray();
            foreach (var valueNode in attrValues)
            {
                if (valueNode is not JsonObject valueObj) continue;
                var dictId = ReadJsonLong(valueObj, "dictionary_value_id");
                var text = (ReadJsonString(valueObj, "value") ?? string.Empty).Trim();

                if (dictId.HasValue && dictId.Value > 0 && byId.TryGetValue(dictId.Value, out var canonicalById))
                {
                    fixedValues.Add(new JsonObject
                    {
                        ["value"] = canonicalById,
                        ["dictionary_value_id"] = dictId.Value
                    });
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(text))
                {
                    var key = NormalizeLookupText(text);
                    if (!string.IsNullOrWhiteSpace(key) && byText.TryGetValue(key, out var hit))
                    {
                        fixedValues.Add(new JsonObject
                        {
                            ["value"] = hit.Value,
                            ["dictionary_value_id"] = hit.Id
                        });
                    }
                }
            }

            if (fixedValues.Count == 0)
            {
                removeIndexes.Add(i); // invalid dictionary values: skip this attribute
                continue;
            }

            attrObj["values"] = fixedValues;
        }

        for (var i = removeIndexes.Count - 1; i >= 0; i--)
        {
            attrs.RemoveAt(removeIndexes[i]);
        }
    }

    private static string NormalizeLookupText(string input)
    {
        return Regex.Replace((input ?? string.Empty).Trim().ToLowerInvariant(), @"\s+", " ");
    }

    private static string NormalizeOzonPrice(string? rawPrice)
    {
        var raw = (rawPrice ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw)) return "0";

        var matches = Regex.Matches(raw, @"\d+(?:[.,]\d+)?");
        decimal picked = 0m;
        foreach (Match match in matches)
        {
            if (!match.Success) continue;
            var token = match.Value.Replace(',', '.');
            if (!decimal.TryParse(token, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value))
                continue;
            if (value <= 0) continue;
            picked = value;
            break;
        }

        if (picked <= 0m)
        {
            var normalized = raw.Replace(',', '.');
            if (!decimal.TryParse(normalized, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out picked))
            {
                picked = 0m;
            }
        }

        if (picked < 0m) picked = Math.Abs(picked);
        if (picked == decimal.Truncate(picked)) return decimal.Truncate(picked).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return picked.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static List<JsonObject> BuildChatFallbackPayloads(string model, string prompt)
    {
        JsonArray BuildMessages() => new()
        {
            new JsonObject
            {
                ["role"] = "user",
                ["content"] = prompt
            }
        };

        return new List<JsonObject>
        {
            new JsonObject
            {
                ["model"] = model,
                ["messages"] = BuildMessages(),
                ["max_tokens"] = ModelChatMaxOutputTokens
            },
            new JsonObject
            {
                ["model"] = model,
                ["messages"] = BuildMessages(),
                ["max_completion_tokens"] = ModelChatMaxOutputTokens
            }
        };
    }

    private async Task NormalizeCategoryTypePairAsync(JsonObject item)
    {
        var categoryId = ReadJsonLong(item, "description_category_id");
        var typeId = ReadJsonLong(item, "type_id");

        try
        {
            // Fast-path: local leaf type mapping is authoritative for (type_id -> description_category_id).
            if (typeId.HasValue && typeId.Value > 0)
            {
                var localLeaf = _localCacheRepository.GetLeafTypeCatalogEntry(typeId.Value);
                if (localLeaf is not null && localLeaf.Value.CategoryId > 0)
                {
                    item["description_category_id"] = localLeaf.Value.CategoryId;
                    item["type_id"] = localLeaf.Value.TypeId;
                    return;
                }
            }

            // Use fresh tree on publish to avoid stale category/type pairs from old cache.
            var tree = await LoadCategoryTreeAsync(true);
            if (tree is null) return;
            var pairs = CollectCategoryTypePairs(ParseCategoryRoots(tree))
                .Where(x => x.TypeId.HasValue && x.TypeId.Value > 0)
                .ToList();
            if (pairs.Count == 0) return;

            if (categoryId.HasValue && categoryId.Value > 0 && typeId.HasValue && typeId.Value > 0)
            {
                var exact = pairs.Any(x => x.CategoryId == categoryId.Value && x.TypeId == typeId.Value);
                if (exact) return;

                var byType = pairs.FirstOrDefault(x => x.TypeId == typeId.Value);
                if (byType is not null)
                {
                    item["description_category_id"] = byType.CategoryId;
                    item["type_id"] = byType.TypeId!.Value;
                    return;
                }

                var byCategory = pairs.FirstOrDefault(x => x.CategoryId == categoryId.Value);
                if (byCategory is not null)
                {
                    item["description_category_id"] = byCategory.CategoryId;
                    item["type_id"] = byCategory.TypeId!.Value;
                    return;
                }
            }

            if ((!typeId.HasValue || typeId.Value <= 0) && categoryId.HasValue && categoryId.Value > 0)
            {
                var byCategory = pairs.FirstOrDefault(x => x.CategoryId == categoryId.Value);
                if (byCategory is not null)
                {
                    item["description_category_id"] = byCategory.CategoryId;
                    item["type_id"] = byCategory.TypeId!.Value;
                    return;
                }
            }

            if (typeId.HasValue && typeId.Value > 0 && (!categoryId.HasValue || categoryId.Value <= 0))
            {
                var byType = pairs.FirstOrDefault(x => x.TypeId == typeId.Value);
                if (byType is not null)
                {
                    item["description_category_id"] = byType.CategoryId;
                    item["type_id"] = byType.TypeId!.Value;
                    return;
                }
            }

            // Fallback: resolve directly from raw tree structure to avoid parser-shape mismatches.
            if (typeId.HasValue && typeId.Value > 0)
            {
                var byTypeRaw = FindParentCategoryIdByTypeIdRaw(tree, typeId.Value);
                if (byTypeRaw.HasValue && byTypeRaw.Value > 0)
                {
                    item["description_category_id"] = byTypeRaw.Value;
                    item["type_id"] = typeId.Value;
                    return;
                }
            }

            var fallback = (categoryId.HasValue && categoryId.Value > 0
                    ? pairs.FirstOrDefault(x => x.CategoryId == categoryId.Value)
                    : null)
                ?? pairs.FirstOrDefault();
            if (fallback is not null)
            {
                item["description_category_id"] = fallback.CategoryId;
                item["type_id"] = fallback.TypeId!.Value;
                return;
            }

            item.Remove("description_category_id");
            item.Remove("type_id");
        }
        catch
        {
            // Keep publish flow resilient. If tree is unavailable, submit original values.
        }
    }

    private static long? FindParentCategoryIdByTypeIdRaw(JsonNode? tree, long targetTypeId)
    {
        var roots = ResolveCategoryArray(tree);
        foreach (var node in roots)
        {
            if (node is not JsonObject obj) continue;
            var found = FindParentCategoryIdByTypeIdRawCore(obj, targetTypeId);
            if (found.HasValue) return found;
        }
        return null;
    }

    private static long? FindParentCategoryIdByTypeIdRawCore(JsonObject categoryNode, long targetTypeId)
    {
        var currentCategoryId = ReadLong(categoryNode, "description_category_id", "descriptionCategoryId", "category_id", "categoryId", "id");
        var children = categoryNode["children"] as JsonArray;
        if (children is null) return null;

        foreach (var child in children)
        {
            if (child is not JsonObject childObj) continue;
            var childTypeId = ReadLong(childObj, "type_id", "typeId");
            if (childTypeId.HasValue && childTypeId.Value == targetTypeId)
            {
                return currentCategoryId;
            }
        }

        foreach (var child in children)
        {
            if (child is not JsonObject childObj) continue;
            var nested = FindParentCategoryIdByTypeIdRawCore(childObj, targetTypeId);
            if (nested.HasValue) return nested;
        }

        return null;
    }

    private async Task EnsureSummaryAndThemeAttributesAsync(JsonObject item, JsonObject root, OzonAccount account)
    {
        var categoryId = ReadJsonLong(item, "description_category_id");
        if (!categoryId.HasValue || categoryId.Value <= 0) return;
        var typeId = ReadJsonLong(item, "type_id");
        var attrs = item["attributes"] as JsonArray ?? new JsonArray();
        item["attributes"] = attrs;

        var attrDefs = await LoadCategoryAttributeDefsAsync(account, categoryId.Value, typeId);
        if (attrDefs.Count == 0) return;

        var descriptionText = FirstNonEmpty(
            ReadJsonString(root, "description_ru"),
            ReadJsonString(root, "description_zh"),
            ReadJsonString(item, "description"));
        var titleText = FirstNonEmpty(
            ReadJsonString(root, "title_ru"),
            ReadJsonString(root, "name_ru"),
            ReadJsonString(root, "title_zh"),
            ReadJsonString(item, "name"));
        var tags = CollectTagTexts(root);

        var summaryDef = attrDefs.FirstOrDefault(a => IsSummaryAttributeName(a.Name) && !a.IsDictionary);
        if (summaryDef is not null && !string.IsNullOrWhiteSpace(descriptionText))
        {
            UpsertAttributeString(attrs, summaryDef.Id, descriptionText);
        }
        if (!string.IsNullOrWhiteSpace(descriptionText))
        {
            // Common free-text summary/annotation ids observed in Ozon payloads.
            UpsertKnownSummaryAttributes(attrs, attrDefs, descriptionText, titleText);
        }

        var hashtagLine = BuildHashtagLine(tags);
        var themeDef = attrDefs.FirstOrDefault(a => IsThemeAttributeName(a.Name) && !a.IsDictionary);
        if (themeDef is not null && !string.IsNullOrWhiteSpace(hashtagLine))
        {
            UpsertAttributeString(attrs, themeDef.Id, hashtagLine);
        }

        // Fallback for common Ozon "Теги" field used by many categories/plugins.
        if (themeDef is null && !string.IsNullOrWhiteSpace(hashtagLine))
        {
            var knownTagAttr = attrDefs.FirstOrDefault(a => a.Id == 23171 && !a.IsDictionary);
            if (knownTagAttr is not null)
            {
                UpsertAttributeString(attrs, knownTagAttr.Id, hashtagLine);
            }
            else
            {
                // Fallback used by similar plugins.
                UpsertAttributeString(attrs, 23171, hashtagLine);
            }
        }
    }

    private static void UpsertKnownSummaryAttributes(
        JsonArray attrs,
        IReadOnlyList<CategoryAttributeDef> defs,
        string descriptionText,
        string titleText)
    {
        // Prefer description; some attributes on Ozon cards are title-like mirrors.
        var summaryValue = string.IsNullOrWhiteSpace(descriptionText) ? titleText : descriptionText;
        if (string.IsNullOrWhiteSpace(summaryValue)) return;

        var defIds = defs.Select(x => x.Id).ToHashSet();

        // Known Ozon semantics:
        // 4191 = Аннотация (summary/marketing description)
        if (defIds.Contains(4191))
        {
            UpsertAttributeString(attrs, 4191, summaryValue);
        }

        // 4180 is often "Название" (title), not description.
        if (defIds.Contains(4180) && !string.IsNullOrWhiteSpace(titleText))
        {
            UpsertAttributeString(attrs, 4180, titleText);
        }

        // Legacy text fields seen in some categories.
        foreach (var id in new long[] { 23028, 23029, 23030 })
        {
            if (defIds.Contains(id))
            {
                UpsertAttributeString(attrs, id, summaryValue);
            }
        }
    }

    private static bool HasAttributeId(JsonArray attrs, long attrId)
    {
        foreach (var node in attrs)
        {
            if (node is not JsonObject obj) continue;
            var id = ReadJsonLong(obj, "id");
            if (id == attrId) return true;
        }
        return false;
    }

    private async Task<List<CategoryAttributeDef>> LoadCategoryAttributeDefsAsync(OzonAccount account, long categoryId, long? typeId)
    {
        var blockedIds = GetBlockedAttributeIdSet();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/description-category/attribute");
        request.Headers.Add("Client-Id", account.SellerId);
        request.Headers.Add("Api-Key", account.ApiKey);
        var body = new JsonObject
        {
            ["description_category_id"] = categoryId,
            ["language"] = "DEFAULT"
        };
        if (typeId.HasValue && typeId.Value > 0)
        {
            body["type_id"] = typeId.Value;
        }
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await SendOzonRequestAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            return new List<CategoryAttributeDef>();
        }

        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        var root = doc.RootElement;
        var list = root;
        if (TryGetProperty(root, "result", out var result))
        {
            list = result;
        }
        if (list.ValueKind != JsonValueKind.Array)
        {
            return new List<CategoryAttributeDef>();
        }

        var defs = new List<CategoryAttributeDef>();
        foreach (var row in list.EnumerateArray())
        {
            var id = GetString(row, "id");
            var name = GetString(row, "name");
            if (!long.TryParse(id, out var parsedId)) continue;
            if (blockedIds.Contains(parsedId)) continue;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var dictionaryId = GetString(row, "dictionary_id");
            defs.Add(new CategoryAttributeDef(
                parsedId,
                name.Trim(),
                !string.IsNullOrWhiteSpace(dictionaryId),
                GetBool(row, "is_required") || GetBool(row, "required"),
                GetBool(row, "is_collection")));
        }
        return defs;
    }

    private static bool IsSummaryAttributeName(string name)
    {
        var x = (name ?? string.Empty).Trim().ToLowerInvariant();
        var tokens = Regex.Matches(x, @"[\p{L}\p{Nd}]+")
            .Select(m => m.Value)
            .ToList();
        return tokens.Any(t => t.StartsWith("аннотац"))
            || tokens.Any(t => t.StartsWith("кратк"))
            || tokens.Any(t => t.StartsWith("описан"))
            || x.Contains("简介")
            || x.Contains("摘要");
    }

    private static bool IsThemeAttributeName(string name)
    {
        var x = (name ?? string.Empty).Trim().ToLowerInvariant();
        var tokens = Regex.Matches(x, @"[\p{L}\p{Nd}]+")
            .Select(m => m.Value)
            .ToList();
        return tokens.Any(t => t.StartsWith("тег"))
            || tokens.Any(t => t.StartsWith("хэшт"))
            || tokens.Any(t => t.StartsWith("ключев"))
            || tokens.Any(t => t == "тема" || t == "темы" || t.StartsWith("темат"))
            || x.Contains("主题")
            || x.Contains("标签");
    }

    private static List<string> CollectTagTexts(JsonObject root)
    {
        // Prefer Russian tags; avoid Chinese tags that may fail Ozon validation.
        var source = FirstNonEmpty(
            ReadJsonString(root, "tags_ru"),
            ReadJsonString(root, "tags"),
            ReadJsonString(root, "tags_zh"));
        if (!string.IsNullOrWhiteSpace(source))
        {
            return source
                .Split(new[] { '#', ',', '，', ';', '；', '|', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToList();
        }

        var result = new List<string>();
        foreach (var key in new[] { "tags_ru", "tags", "tags_zh" })
        {
            if (root[key] is not JsonArray arr) continue;
            foreach (var item in arr)
            {
                if (item is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                {
                    result.Add(s.Trim());
                }
            }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    private static string BuildHashtagLine(IReadOnlyList<string> tags)
    {
        if (tags is null || tags.Count == 0) return string.Empty;
        var normalized = tags
            .Select(NormalizeTagToken)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        var hashtags = normalized
            .Select(tag => tag.Length > 30 ? tag[..30].Trim('_') : tag)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => $"#{tag}")
            .ToList();
        return string.Join(" ", hashtags);
    }

    private static string NormalizeTagToken(string? input)
    {
        var value = (input ?? string.Empty).Trim().TrimStart('#');
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        value = Regex.Replace(value, @"\s+", "_");
        // Keep only English/Russian letters, digits and underscore.
        value = Regex.Replace(value, @"[^A-Za-zА-Яа-яЁё0-9_]+", string.Empty);
        value = Regex.Replace(value, @"_+", "_").Trim('_');
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return value;
    }

    private static void UpsertAttributeString(JsonArray attrs, long attrId, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        UpsertAttributeStrings(attrs, attrId, new List<string> { value.Trim() });
    }

    private static void UpsertAttributeStrings(JsonArray attrs, long attrId, IReadOnlyList<string> values)
    {
        var cleaned = values
            .Select(v => (v ?? string.Empty).Trim())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (cleaned.Count == 0) return;

        JsonObject? target = null;
        foreach (var node in attrs)
        {
            if (node is not JsonObject obj) continue;
            var id = ReadJsonLong(obj, "id");
            if (id == attrId)
            {
                target = obj;
                break;
            }
        }
        if (target is null)
        {
            target = new JsonObject { ["id"] = attrId, ["values"] = new JsonArray() };
            attrs.Add(target);
        }

        var arr = target["values"] as JsonArray ?? new JsonArray();
        target["values"] = arr;
        arr.Clear();
        foreach (var value in cleaned)
        {
            arr.Add(new JsonObject { ["value"] = value });
        }
    }

    private static void UpsertAttributeDictionaryValue(JsonArray attrs, long attrId, long dictionaryValueId, string value)
    {
        if (dictionaryValueId <= 0 || string.IsNullOrWhiteSpace(value)) return;
        JsonObject? target = null;
        foreach (var node in attrs)
        {
            if (node is not JsonObject obj) continue;
            var id = ReadJsonLong(obj, "id");
            if (id == attrId)
            {
                target = obj;
                break;
            }
        }
        if (target is null)
        {
            target = new JsonObject { ["id"] = attrId, ["values"] = new JsonArray() };
            attrs.Add(target);
        }
        var arr = new JsonArray
        {
            new JsonObject
            {
                ["value"] = value.Trim(),
                ["dictionary_value_id"] = dictionaryValueId
            }
        };
        target["values"] = arr;
    }

    private static bool HasNonEmptyAttributeValue(JsonArray attrs, long attrId)
    {
        foreach (var node in attrs)
        {
            if (node is not JsonObject obj) continue;
            var id = ReadJsonLong(obj, "id");
            if (id != attrId) continue;
            if (obj["values"] is not JsonArray values || values.Count == 0) return false;
            foreach (var valueNode in values)
            {
                if (valueNode is not JsonObject valueObj) continue;
                var valueText = ReadJsonString(valueObj, "value");
                if (!string.IsNullOrWhiteSpace(valueText)) return true;
            }
            return false;
        }
        return false;
    }

    private async Task<List<DictionaryValueDef>> LoadAttributeValuesAsync(
        OzonAccount account,
        long categoryId,
        long? typeId,
        long attributeId,
        bool forceRefresh = false,
        Action<string>? progress = null)
    {
        var cacheKey = BuildAttributeValuesCacheKey(attributeId);
        var legacyCacheKey = BuildLegacyAttributeValuesCacheKey(categoryId, typeId, attributeId);
        progress?.Invoke("检查缓存");
        if (!forceRefresh)
        {
            var cached = ReadCachedAttributeValues(cacheKey, legacyCacheKey);
            if (cached is not null)
            {
                progress?.Invoke($"命中缓存 {cached.Count} 条");
                return cached;
            }
        }
        if (forceRefresh)
        {
            AttributeValuesNotFoundCache.TryRemove(cacheKey, out _);
            AttributeValuesNotFoundCache.TryRemove(legacyCacheKey, out _);
        }
        if (AttributeValuesNotFoundCache.ContainsKey(cacheKey) || AttributeValuesNotFoundCache.ContainsKey(legacyCacheKey))
        {
            _localCacheRepository.RecordAttributeValueFetchStat(attributeId, categoryId, typeId, "not_found");
            return new List<DictionaryValueDef>();
        }

        var body = new JsonObject
        {
            ["description_category_id"] = categoryId,
            ["attribute_id"] = attributeId,
            ["language"] = "DEFAULT",
            ["limit"] = 200,
            ["last_value_id"] = 0
        };
        if (typeId.HasValue && typeId.Value > 0)
        {
            body["type_id"] = typeId.Value;
        }
        var bodyText = body.ToJsonString();

        progress?.Invoke("请求可选值");
        using var response = await PostAttributeValuesAsync(account, bodyText);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode == 404)
            {
                var endpointUnavailable = text.Contains("attribute_values_endpoint_unavailable", StringComparison.OrdinalIgnoreCase);
                if (!endpointUnavailable)
                {
                    AttributeValuesNotFoundCache[cacheKey] = 1;
                    AttributeValuesNotFoundCache[legacyCacheKey] = 1;
                }
                _localCacheRepository.RecordAttributeValueFetchStat(attributeId, categoryId, typeId, endpointUnavailable ? "endpoint_unavailable" : "not_found");
            }
            else
            {
                _localCacheRepository.RecordAttributeValueFetchStat(attributeId, categoryId, typeId, "error");
            }
            return new List<DictionaryValueDef>();
        }
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        if (!TryGetProperty(doc.RootElement, "result", out var result) || result.ValueKind != JsonValueKind.Array)
        {
            _localCacheRepository.RecordAttributeValueFetchStat(attributeId, categoryId, typeId, "empty");
            return new List<DictionaryValueDef>();
        }

        var output = new List<DictionaryValueDef>();
        foreach (var row in result.EnumerateArray())
        {
            var idText = GetString(row, "id");
            var value = GetString(row, "value");
            if (!long.TryParse(idText, out var id)) continue;
            if (string.IsNullOrWhiteSpace(value)) continue;
            output.Add(new DictionaryValueDef(id, value.Trim(), string.Empty));
        }

        progress?.Invoke($"拉取完成 {output.Count} 条，翻译中");
        output = await FillDictionaryValueTranslationsAsync(output, progress);
        SaveCachedAttributeValues(cacheKey, output);
        _localCacheRepository.RecordAttributeValueFetchStat(attributeId, categoryId, typeId, output.Count > 0 ? "success" : "empty");
        progress?.Invoke("写入缓存完成");
        return output;
    }

    private async Task<HttpResponseMessage> SendOzonRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        await _ozonConcurrencyGate.WaitAsync(cancellationToken);
        try
        {
            await WaitForOzonRateSlotAsync(cancellationToken);
            return await _httpClient.SendAsync(request, cancellationToken);
        }
        finally
        {
            _ozonConcurrencyGate.Release();
        }
    }

    private async Task WaitForOzonRateSlotAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_ozonRateLock)
            {
                var now = DateTimeOffset.UtcNow;
                if (now >= _ozonNextAllowedAt)
                {
                    _ozonNextAllowedAt = now.Add(OzonGlobalMinInterval);
                    return;
                }
                wait = _ozonNextAllowedAt - now;
            }

            if (wait <= TimeSpan.Zero)
            {
                continue;
            }

            await Task.Delay(wait, cancellationToken);
        }
    }


    private async Task<HttpResponseMessage> PostAttributeValuesAsync(OzonAccount account, string bodyText)
    {
        async Task<HttpResponseMessage> PostToAsync(string path)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}{path}");
            req.Headers.Add("Client-Id", account.SellerId);
            req.Headers.Add("Api-Key", account.ApiKey);
            req.Content = new StringContent(bodyText, Encoding.UTF8, "application/json");
            return await SendOzonRequestAsync(req);
        }

        string? selectedPath;
        DateTimeOffset nextProbeAt;
        lock (_attributeValuesEndpointLock)
        {
            selectedPath = _attributeValuesEndpointPath;
            nextProbeAt = _attributeValuesEndpointNextProbeAt;
        }

        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            var direct = await PostToAsync(selectedPath!);
            if ((int)direct.StatusCode != 404)
            {
                return direct;
            }

            if (!await IsEndpointNotFound404Async(direct))
            {
                return direct;
            }

            direct.Dispose();
            lock (_attributeValuesEndpointLock)
            {
                _attributeValuesEndpointPath = null;
                _attributeValuesEndpointNextProbeAt = DateTimeOffset.MinValue;
            }
        }

        if (DateTimeOffset.UtcNow < nextProbeAt)
        {
            return BuildAttributeValuesEndpointUnavailableResponse();
        }

        await _attributeValuesProbeGate.WaitAsync();
        try
        {
            lock (_attributeValuesEndpointLock)
            {
                selectedPath = _attributeValuesEndpointPath;
                nextProbeAt = _attributeValuesEndpointNextProbeAt;
            }

            if (!string.IsNullOrWhiteSpace(selectedPath))
            {
                var direct = await PostToAsync(selectedPath!);
                if ((int)direct.StatusCode != 404)
                {
                    return direct;
                }

                if (!await IsEndpointNotFound404Async(direct))
                {
                    return direct;
                }

                direct.Dispose();
                lock (_attributeValuesEndpointLock)
                {
                    _attributeValuesEndpointPath = null;
                    _attributeValuesEndpointNextProbeAt = DateTimeOffset.MinValue;
                }
            }

            if (DateTimeOffset.UtcNow < nextProbeAt)
            {
                return BuildAttributeValuesEndpointUnavailableResponse();
            }

            var candidates = new[]
            {
                "/v1/description-category/attribute/values",
                "/v2/category/attribute/values"
            };

            HttpResponseMessage? last = null;
            foreach (var path in candidates)
            {
                var response = await PostToAsync(path);
                if ((int)response.StatusCode == 404)
                {
                    if (!await IsEndpointNotFound404Async(response))
                    {
                        lock (_attributeValuesEndpointLock)
                        {
                            _attributeValuesEndpointPath = path;
                            _attributeValuesEndpointNextProbeAt = DateTimeOffset.MinValue;
                        }
                        last?.Dispose();
                        return response;
                    }
                    last?.Dispose();
                    last = response;
                    continue;
                }

                lock (_attributeValuesEndpointLock)
                {
                    _attributeValuesEndpointPath = path;
                    _attributeValuesEndpointNextProbeAt = DateTimeOffset.MinValue;
                }
                last?.Dispose();
                return response;
            }

            lock (_attributeValuesEndpointLock)
            {
                _attributeValuesEndpointPath = null;
                _attributeValuesEndpointNextProbeAt = DateTimeOffset.UtcNow.AddMinutes(20);
            }
            last?.Dispose();
            return BuildAttributeValuesEndpointUnavailableResponse();
        }
        finally
        {
            _attributeValuesProbeGate.Release();
        }
    }

    private static HttpResponseMessage BuildAttributeValuesEndpointUnavailableResponse()
    {
        return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
        {
            Content = new StringContent("{\"message\":\"attribute_values_endpoint_unavailable\"}", Encoding.UTF8, "application/json")
        };
    }

    private static async Task<bool> IsEndpointNotFound404Async(HttpResponseMessage response)
    {
        if ((int)response.StatusCode != 404)
        {
            return false;
        }

        var body = await response.Content.ReadAsStringAsync();
        response.Content = new StringContent(
            body ?? string.Empty,
            Encoding.UTF8,
            response.Content?.Headers?.ContentType?.MediaType ?? "application/json");

        var text = (body ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (text.Contains("404 page not found", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private List<DictionaryValueDef>? ReadCachedAttributeValues(string cacheKey, string? fallbackKey = null)
    {
        var attrId = TryParseAttributeIdFromCacheKey(cacheKey) ?? TryParseAttributeIdFromCacheKey(fallbackKey);
        if (attrId.HasValue && attrId.Value > 0)
        {
            var sqlValues = _localCacheRepository.GetAttributeValues(attrId.Value);
            if (sqlValues.Count > 0)
            {
                return sqlValues.Select(v => new DictionaryValueDef(v.ValueId, v.Value, v.Zh)).ToList();
            }
        }

        var root = GetAttributeValuesCacheRoot();
        lock (_attrValueCacheLock)
        {
            var entries = root["entries"] as JsonObject;
            var entry = entries?[cacheKey] as JsonObject;
            if (entry is null && !string.IsNullOrWhiteSpace(fallbackKey))
            {
                entry = entries?[fallbackKey!] as JsonObject;
            }
            var values = entry?["values"] as JsonArray;
            if (values is null)
            {
                return null;
            }

            var output = new List<DictionaryValueDef>();
            foreach (var node in values)
            {
                if (node is not JsonObject obj) continue;
                var id = ReadJsonLong(obj, "id");
                var value = ReadJsonString(obj, "value");
                if (!id.HasValue || id.Value <= 0 || string.IsNullOrWhiteSpace(value)) continue;
                var zh = ReadJsonString(obj, "zh") ?? string.Empty;
                output.Add(new DictionaryValueDef(id.Value, value.Trim(), zh.Trim()));
            }
            return output;
        }
    }

    private static string BuildAttributeValuesCacheKey(long attributeId)
        => $"attr:{attributeId}";

    private static string BuildLegacyAttributeValuesCacheKey(long categoryId, long? typeId, long attributeId)
        => $"{categoryId}:{typeId?.ToString() ?? "0"}:{attributeId}";

    private void SaveCachedAttributeValues(string cacheKey, IReadOnlyList<DictionaryValueDef> values)
    {
        var attrId = TryParseAttributeIdFromCacheKey(cacheKey);
        if (attrId.HasValue && attrId.Value > 0)
        {
            _localCacheRepository.UpsertAttributeValues(attrId.Value, values.Select(v => (v.Id, v.Value, string.IsNullOrWhiteSpace(v.Zh) ? null : v.Zh)).ToList());
            _localCacheRepository.UpsertTranslations(values.Where(v => !string.IsNullOrWhiteSpace(v.Zh)).ToDictionary(v => v.Value, v => v.Zh, StringComparer.Ordinal));
        }

        var root = GetAttributeValuesCacheRoot();
        lock (_attrValueCacheLock)
        {
            var entries = root["entries"] as JsonObject;
            if (entries is null)
            {
                entries = new JsonObject();
                root["entries"] = entries;
            }

            var array = new JsonArray();
            foreach (var row in values)
            {
                var item = new JsonObject
                {
                    ["id"] = row.Id,
                    ["value"] = row.Value
                };
                if (!string.IsNullOrWhiteSpace(row.Zh))
                {
                    item["zh"] = row.Zh;
                }
                array.Add(item);
            }

            entries[cacheKey] = new JsonObject
            {
                ["cachedAt"] = DateTimeOffset.UtcNow.ToString("O"),
                ["values"] = array
            };
            root["updatedAt"] = DateTimeOffset.UtcNow.ToString("O");
            SaveAttributeValuesCacheUnsafe(root);
        }
    }

    private static long? TryParseAttributeIdFromCacheKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var text = key.Trim();
        if (text.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(text.Substring(5), out var attrId) && attrId > 0) return attrId;
            return null;
        }
        var parts = text.Split(':');
        if (parts.Length == 3 && long.TryParse(parts[2], out var legacyAttrId) && legacyAttrId > 0) return legacyAttrId;
        return null;
    }

    private async Task<List<DictionaryValueDef>> FillDictionaryValueTranslationsAsync(List<DictionaryValueDef> values, Action<string>? progress = null)
    {
        if (values.Count == 0) return values;
        var unique = values
            .Select(x => x.Value.Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (unique.Count == 0) return values;

        var translated = await GetCachedOrTranslatedTextMapAsync(unique, progress);
        var output = new List<DictionaryValueDef>(values.Count);
        foreach (var row in values)
        {
            translated.TryGetValue(row.Value, out var zh);
            output.Add(new DictionaryValueDef(row.Id, row.Value, string.IsNullOrWhiteSpace(zh) ? row.Value : zh.Trim()));
        }
        return output;
    }

    private async Task<Dictionary<string, string>> GetCachedOrTranslatedTextMapAsync(IReadOnlyList<string> texts, Action<string>? progress = null)
    {
        var root = GetAttributeValuesCacheRoot();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        List<string> missing = new();
        lock (_attrValueCacheLock)
        {
            var translations = root["translations"] as JsonObject;
            if (translations is null)
            {
                translations = new JsonObject();
                root["translations"] = translations;
            }

            foreach (var text in texts.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var key = text.Trim();
                var cached = translations[key]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    result[key] = cached.Trim();
                }
                else
                {
                    missing.Add(key);
                }
            }
        }

        if (missing.Count == 0) return result;
        progress?.Invoke($"翻译子进度：命中 {result.Count}，待翻译 {missing.Count}");

        Dictionary<string, string> translated;
        try
        {
            translated = await TranslateCategoryNamesAsync(missing, step => progress?.Invoke($"翻译子进度：{step}"));
        }
        catch
        {
            translated = missing.ToDictionary(x => x, x => x, StringComparer.Ordinal);
        }

        lock (_attrValueCacheLock)
        {
            var translations = root["translations"] as JsonObject ?? new JsonObject();
            root["translations"] = translations;
            foreach (var text in missing)
            {
                translated.TryGetValue(text, out var zhRaw);
                var zh = string.IsNullOrWhiteSpace(zhRaw) ? text : zhRaw.Trim();
                translations[text] = zh;
                result[text] = zh;
            }
            root["updatedAt"] = DateTimeOffset.UtcNow.ToString("O");
            SaveAttributeValuesCacheUnsafe(root);
        }

        return result;
    }

    private JsonObject GetAttributeValuesCacheRoot()
    {
        lock (_attrValueCacheLock)
        {
            if (_attrValueCache is not null)
            {
                return _attrValueCache;
            }

            JsonObject root = new();
            try
            {
                if (CacheExists(CategoryAttrValuesCachePath))
                {
                    root = JsonNode.Parse(ReadTextWithRetry(CategoryAttrValuesCachePath, Encoding.UTF8)) as JsonObject ?? new JsonObject();
                }
            }
            catch
            {
                root = new JsonObject();
            }

            root["entries"] ??= new JsonObject();
            root["translations"] ??= new JsonObject();
            _attrValueCache = root;
            return _attrValueCache;
        }
    }

    private void SaveAttributeValuesCacheUnsafe(JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CategoryAttrValuesCachePath)!);
        WriteTextWithRetry(CategoryAttrValuesCachePath, root.ToJsonString(), Encoding.UTF8);
    }

    private static DictionaryValueDef? PickDictionaryValue(
        CategoryAttributeDef def,
        IReadOnlyList<DictionaryValueDef> options,
        string? title,
        string? description,
        IReadOnlyList<string>? tags)
    {
        if (options.Count == 0) return null;
        var corpus = $"{title} {description} {string.Join(" ", tags ?? Array.Empty<string>())}".ToLowerInvariant();

        if (def.Id == 9163 || def.Name.Contains("пол", StringComparison.OrdinalIgnoreCase))
        {
            if (ContainsAny(corpus, "男", "male", "man", "men", "муж", "парн")) return FindOption(options, "муж") ?? options[0];
            if (ContainsAny(corpus, "女", "female", "woman", "women", "жен", "дев")) return FindOption(options, "жен") ?? options[0];
            if (ContainsAny(corpus, "boy", "маль", "для маль")) return FindOption(options, "маль") ?? options[0];
            if (ContainsAny(corpus, "girl", "для дев", "девоч")) return FindOption(options, "дев") ?? options[0];
        }

        return options[0];
    }

    private static bool ContainsAny(string text, params string[] tokens)
        => tokens.Any(token => text.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static DictionaryValueDef? FindOption(IReadOnlyList<DictionaryValueDef> options, string part)
        => options.FirstOrDefault(x => x.Value.Contains(part, StringComparison.OrdinalIgnoreCase));

    private static JsonArray ResolveImages(JsonObject ozon, JsonObject item, JsonObject root)
    {
        var output = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in EnumerateImageUrls(ozon["images"]))
        {
            if (seen.Add(url)) output.Add(url);
        }
        foreach (var url in EnumerateImageUrls(item["images"]))
        {
            if (seen.Add(url)) output.Add(url);
        }
        foreach (var url in EnumerateImageUrls(root["images"]))
        {
            if (seen.Add(url)) output.Add(url);
        }
        foreach (var url in EnumerateImageUrls(root["images_selected"]))
        {
            if (seen.Add(url)) output.Add(url);
        }

        var primary = FirstNonEmpty(
            ReadJsonString(ozon, "primary_image"),
            ReadJsonString(item, "primary_image"),
            ReadJsonString(root, "primary_image"));
        if (!string.IsNullOrWhiteSpace(primary) && seen.Add(primary))
        {
            output.Add(primary);
        }
        return output;
    }

    private static IEnumerable<string> EnumerateImageUrls(JsonNode? node)
    {
        if (node is not JsonArray arr) yield break;
        foreach (var item in arr)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var raw) && !string.IsNullOrWhiteSpace(raw))
            {
                yield return raw.Trim();
                continue;
            }

            if (item is JsonObject obj)
            {
                var url = ReadJsonString(obj, "url");
                if (!string.IsNullOrWhiteSpace(url))
                {
                    yield return url;
                }
            }
        }
    }

    private static JsonArray ResolveAttributes(JsonObject ozon, JsonObject item, JsonObject root)
    {
        if (ozon["attributes"] is JsonArray ready && LooksLikeOzonAttributes(ready))
        {
            return ready.DeepClone() as JsonArray ?? new JsonArray();
        }
        if (item["attributes"] is JsonArray itemAttrs)
        {
            var normalized = NormalizeExternalAttributes(itemAttrs);
            if (normalized.Count > 0) return normalized;
        }
        if (root["attributes"] is JsonArray attrs && LooksLikeOzonAttributes(attrs))
        {
            return attrs.DeepClone() as JsonArray ?? new JsonArray();
        }
        if (root["props"] is JsonArray props && LooksLikeOzonAttributes(props))
        {
            return props.DeepClone() as JsonArray ?? new JsonArray();
        }
        return new JsonArray();
    }

    private static JsonArray NormalizeExternalAttributes(JsonArray attrs)
    {
        var output = new JsonArray();
        foreach (var node in attrs)
        {
            if (node is not JsonObject src) continue;
            var id = ReadJsonLong(src, "id", "attribute_id");
            if (!id.HasValue || id.Value <= 0) continue;

            var valuesOut = new JsonArray();
            if (src["values"] is JsonArray values)
            {
                foreach (var valueNode in values)
                {
                    if (valueNode is not JsonObject valueObj) continue;
                    var valueText = ReadJsonString(valueObj, "value");
                    if (string.IsNullOrWhiteSpace(valueText)) continue;
                    var outObj = new JsonObject
                    {
                        ["value"] = valueText
                    };
                    var dictionaryValueId = ReadJsonLong(valueObj, "dictionary_value_id");
                    if (dictionaryValueId.HasValue && dictionaryValueId.Value > 0)
                    {
                        outObj["dictionary_value_id"] = dictionaryValueId.Value;
                    }
                    valuesOut.Add(outObj);
                }
            }

            if (valuesOut.Count == 0) continue;
            output.Add(new JsonObject
            {
                ["id"] = id.Value,
                ["values"] = valuesOut
            });
        }
        return output;
    }

    private static void EnsureModelNameAttribute(JsonObject item, string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return;
        if (item["attributes"] is not JsonArray attrs)
        {
            attrs = new JsonArray();
            item["attributes"] = attrs;
        }

        foreach (var attrNode in attrs)
        {
            if (attrNode is not JsonObject attr) continue;
            var id = ReadJsonLong(attr, "id");
            if (id != 9048) continue;

            var values = attr["values"] as JsonArray;
            if (values is null || values.Count == 0)
            {
                attr["values"] = new JsonArray(new JsonObject { ["value"] = modelName });
                return;
            }

            var hasValue = values.Any(v =>
                v is JsonObject obj &&
                ReadJsonString(obj, "value") is string s &&
                !string.IsNullOrWhiteSpace(s));
            if (!hasValue)
            {
                values.Add(new JsonObject { ["value"] = modelName });
            }
            return;
        }

        attrs.Add(new JsonObject
        {
            ["id"] = 9048,
            ["values"] = new JsonArray(new JsonObject { ["value"] = modelName })
        });
    }

    private void ApplyGlobalAttributeFilter(JsonObject item)
    {
        if (item["attributes"] is not JsonArray attrs) return;
        var blocked = GetBlockedAttributeIdSet();
        item["attributes"] = FilterAttributes(attrs, blocked, removeEmpty: true);
    }

    private static List<long> GetBlockedAttributeIdList() => new();

    private static HashSet<long> GetBlockedAttributeIdSet() => new();

    private static Dictionary<long, string> ParseDefaultValueMap(string? raw)
    {
        var result = new Dictionary<long, string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        var text = raw.Trim();
        if (text.StartsWith("{", StringComparison.Ordinal) && text.EndsWith("}", StringComparison.Ordinal))
        {
            try
            {
                var node = JsonNode.Parse(text);
                if (node is JsonObject obj)
                {
                    foreach (var kv in obj)
                    {
                        if (!long.TryParse(kv.Key, out var id) || id <= 0) continue;
                        var value = kv.Value?.GetValue<string?>() ?? kv.Value?.ToJsonString()?.Trim('"') ?? string.Empty;
                        result[id] = value.Trim();
                    }
                    return result;
                }
            }
            catch
            {
                // fallback to line parsing
            }
        }

        var lines = text
            .Replace("\r", string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var idx = line.IndexOf('=');
            if (idx <= 0) idx = line.IndexOf(':');
            if (idx <= 0) idx = line.IndexOf('：');
            if (idx <= 0) continue;
            var idText = line[..idx].Trim();
            var valueText = line[(idx + 1)..].Trim();
            if (!long.TryParse(idText, out var id) || id <= 0) continue;
            result[id] = valueText;
        }
        return result;
    }

    private static HashSet<long> ParseAttributeIds(string? raw)
    {
        var output = new HashSet<long>();
        if (string.IsNullOrWhiteSpace(raw)) return output;

        var text = raw.Trim();
        if (text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal))
        {
            try
            {
                var node = JsonNode.Parse(text);
                if (node is JsonArray arr)
                {
                    foreach (var child in arr)
                    {
                        if (child is JsonValue jv && jv.TryGetValue<long>(out var idNum) && idNum > 0)
                        {
                            output.Add(idNum);
                            continue;
                        }
                        var s = child?.ToJsonString()?.Trim('"');
                        if (!string.IsNullOrWhiteSpace(s) && long.TryParse(s, out var id) && id > 0)
                        {
                            output.Add(id);
                        }
                    }
                    return output;
                }
            }
            catch
            {
                // fallback to plain text parsing
            }
        }

        foreach (var token in text.Split(new[] { ',', '，', ';', '；', '|', '\n', '\r', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(token, out var id) && id > 0)
            {
                output.Add(id);
            }
        }
        return output;
    }

    private static JsonArray FilterAttributes(JsonArray attrs, HashSet<long> blockedIds, bool removeEmpty)
    {
        var result = new JsonArray();
        foreach (var node in attrs)
        {
            if (node is not JsonObject obj) continue;
            var id = ReadJsonLong(obj, "id");
            if (!id.HasValue || id.Value <= 0) continue;
            if (blockedIds.Contains(id.Value)) continue;

            if (obj["values"] is not JsonArray values || values.Count == 0)
            {
                if (!removeEmpty)
                {
                    result.Add(new JsonObject
                    {
                        ["id"] = id.Value,
                        ["values"] = new JsonArray()
                    });
                }
                continue;
            }

            var cleanedValues = new JsonArray();
            foreach (var valueNode in values)
            {
                if (valueNode is not JsonObject valueObj) continue;
                var valueText = ReadJsonString(valueObj, "value");
                var dictId = ReadJsonLong(valueObj, "dictionary_value_id");
                if (string.IsNullOrWhiteSpace(valueText) && (!dictId.HasValue || dictId.Value <= 0)) continue;
                var outObj = new JsonObject();
                if (!string.IsNullOrWhiteSpace(valueText)) outObj["value"] = valueText.Trim();
                if (dictId.HasValue && dictId.Value > 0) outObj["dictionary_value_id"] = dictId.Value;
                cleanedValues.Add(outObj);
            }

            if (cleanedValues.Count == 0 && removeEmpty) continue;
            result.Add(new JsonObject
            {
                ["id"] = id.Value,
                ["values"] = cleanedValues
            });
        }
        return result;
    }

    private static bool LooksLikeOzonAttributes(JsonArray attrs)
    {
        foreach (var item in attrs)
        {
            if (item is not JsonObject obj) continue;
            var hasId = ReadJsonLong(obj, "id").HasValue;
            var values = obj["values"] as JsonArray;
            if (hasId && values is not null && values.Count > 0) return true;
        }
        return false;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return string.Empty;
    }

    private static string? ReadJsonString(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj[key] is JsonValue value && value.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
            {
                return s.Trim();
            }
        }
        return null;
    }

    private static long? ReadJsonLong(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj[key] is not JsonValue value) continue;
            if (value.TryGetValue<long>(out var l)) return l;
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<string>(out var s) && long.TryParse(s, out var parsed)) return parsed;
        }
        return null;
    }

    private static double? ReadJsonDouble(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj[key] is not JsonValue value) continue;
            if (value.TryGetValue<double>(out var d)) return d;
            if (value.TryGetValue<long>(out var l)) return l;
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<string>(out var s) && double.TryParse(s, out var parsed)) return parsed;
        }
        return null;
    }

    private async Task<JsonNode?> FetchAndCacheCategoryTreeAsync()
    {
        var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/description-category/tree");
        request.Headers.Add("Client-Id", account.SellerId);
        request.Headers.Add("Api-Key", account.ApiKey);
        request.Content = new StringContent("{\"language\":\"DEFAULT\"}", Encoding.UTF8, "application/json");

        using var response = await SendOzonRequestAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(responseText);
        }

        return JsonNode.Parse(responseText);
    }

    private async Task BuildCatalogWarehouseAsync()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var completed = 0;
        var failed = 0;
        try
        {
            SetCatalogWarehouseSyncState(s => s with
            {
                Running = true,
                Total = 0,
                Completed = 0,
                Failed = 0,
                Current = string.Empty,
                Message = $"Start sync... limiter: {OzonGlobalMaxConcurrency} concurrency, {OzonGlobalMinInterval.TotalMilliseconds:0}ms interval",
                StartedAt = startedAt,
                CompletedAt = null
            });

            EnsureCatalogWarehouseMigrationCleaned();

            var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
            SetCatalogWarehouseSyncState(s => s with { Current = "STEP 1/4", Message = "Fetch category tree..." });
            var tree = await FetchAndCacheCategoryTreeAsync() ?? throw new InvalidOperationException("category_tree_not_ready");
            try { SyncCategoryTreeToSql(tree); } catch { }

            SetCatalogWarehouseSyncState(s => s with { Current = "STEP 1/4", Message = "Parse tree..." });
            var roots = ParseCategoryRoots(tree);
            var categoryRows = new List<(long CategoryId, long? ParentCategoryId, string Name, string? NameZh, bool Disabled, string Path)>();
            var typeRows = new List<(long TypeId, long CategoryId, string Name, string? NameZh, bool Disabled, string Path)>();
            BuildWarehouseTreeRows(roots, categoryRows, typeRows);
            if (categoryRows.Count == 0 || typeRows.Count == 0)
            {
                throw new InvalidOperationException("empty_category_or_type_tree");
            }

            SetCatalogWarehouseSyncState(s => s with { Current = "STEP 1/4", Message = $"Write local tree: categories {categoryRows.Count}, types {typeRows.Count}" });
            _localCacheRepository.UpsertCategoryTreeWarehouse(
                categoryRows.Select(x => (x.CategoryId, x.ParentCategoryId, x.Name, x.NameZh, x.Disabled, x.Path)).ToList(),
                typeRows.Select(x => (x.TypeId, x.CategoryId, x.Name, x.NameZh, x.Disabled, x.Path)).ToList());

            var pendingTypes = _localCacheRepository.GetLeafTypesForAttributeSyncPending();
            var totalCompleted = 0;

            SetCatalogWarehouseSyncState(s => s with
            {
                Total = pendingTypes.Count,
                Completed = 0,
                Failed = failed,
                Current = "STEP 2/4",
                Message = $"Attribute definition phase: {pendingTypes.Count} types | workers {WarehouseSyncWorkerCount}"
            });
            await Parallel.ForEachAsync(
                pendingTypes.Select((row, index) => (row, index)),
                new ParallelOptions { MaxDegreeOfParallelism = WarehouseSyncWorkerCount },
                async (item, _) =>
                {
                    var row = item.row;
                    SetCatalogWarehouseSyncState(s => s with
                    {
                        Current = $"STEP 2/4 | Type {item.index + 1}/{pendingTypes.Count} | TypeId {row.TypeId}",
                        Message = $"Load attribute definitions: {row.Path}"
                    });

                    try
                    {
                        var defsRaw = await LoadCategoryAttributeDefsAsync(account, row.CategoryId, row.TypeId);
                        var defs = defsRaw
                            .Where(x => x.Id > 0)
                            .GroupBy(x => x.Id)
                            .Select(g =>
                            {
                                var first = g.First();
                                return first with
                                {
                                    IsRequired = g.Any(x => x.IsRequired),
                                    IsCollection = g.Any(x => x.IsCollection),
                                    IsDictionary = g.Any(x => x.IsDictionary)
                                };
                            })
                            .ToList();

                        SetCatalogWarehouseSyncState(s => s with { Message = $"Write attribute mapping: TypeId {row.TypeId} | attrs {defs.Count}" });
                        lock (_warehouseDbWriteLock)
                        {
                            _localCacheRepository.UpsertAttributesAndRelations(
                                row.TypeId,
                                defs.Select(x => (x.Id, x.Name, (string?)null, x.IsRequired, x.IsCollection, x.IsDictionary)).ToList());
                            _localCacheRepository.MarkTypeSyncCheckpoint(row.TypeId, attributesDone: true, valuesDone: false, null);
                        }
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failed);
                        lock (_warehouseDbWriteLock)
                        {
                            _localCacheRepository.MarkTypeSyncCheckpoint(row.TypeId, attributesDone: false, valuesDone: false, ex.Message);
                        }
                    }
                    finally
                    {
                        Interlocked.Increment(ref totalCompleted);
                        completed = totalCompleted;
                        SetCatalogWarehouseSyncState(s => s with
                        {
                            Completed = totalCompleted,
                            Failed = failed
                        });
                    }
                });

            var valueTypes = _localCacheRepository.GetLeafTypesForValueSyncPending();
            var totalWork = pendingTypes.Count + valueTypes.Count;
            SetCatalogWarehouseSyncState(s => s with
            {
                Total = totalWork,
                Completed = totalCompleted,
                Failed = failed,
                Current = "STEP 3/4",
                Message = $"Attribute values phase: {valueTypes.Count} types | workers {WarehouseSyncWorkerCount}"
            });
            await Parallel.ForEachAsync(
                valueTypes.Select((row, index) => (row, index)),
                new ParallelOptions { MaxDegreeOfParallelism = WarehouseSyncWorkerCount },
                async (item, _) =>
                {
                    var row = item.row;
                    try
                    {
                        var attrs = _localCacheRepository.GetDictionaryLikeAttributesByType(row.TypeId);
                        for (var attrIndex = 0; attrIndex < attrs.Count; attrIndex++)
                        {
                            var attr = attrs[attrIndex];
                            SetCatalogWarehouseSyncState(s => s with
                            {
                                Current = $"STEP 3/4 | Type {item.index + 1}/{valueTypes.Count} | Attr {attrIndex + 1}/{attrs.Count} | #{attr.AttributeId}",
                                Message = $"Sync values: {row.Path}"
                            });

                            if (ShouldSkipAttributeValueSync(attr.AttributeId, attr.Name, attr.IsDictionary))
                            {
                                SetCatalogWarehouseSyncState(s => s with { Message = $"Skip attribute #{attr.AttributeId} by value-candidate filter" });
                                continue;
                            }
                            if (_localCacheRepository.IsAttributeValueCandidateSuppressed(attr.AttributeId))
                            {
                                SetCatalogWarehouseSyncState(s => s with { Message = $"Skip attribute #{attr.AttributeId} by fetch-stat suppression" });
                                continue;
                            }

                            var valuesRaw = await LoadAttributeValuesAsync(
                                account,
                                row.CategoryId,
                                row.TypeId,
                                attr.AttributeId,
                                forceRefresh: false);
                            if (valuesRaw.Count == 0)
                            {
                                SetCatalogWarehouseSyncState(s => s with { Message = $"No values for attribute #{attr.AttributeId}" });
                                continue;
                            }
                            if (valuesRaw.Count > 2000)
                            {
                                SetCatalogWarehouseSyncState(s => s with { Message = $"Skip oversized values for attribute #{attr.AttributeId} | {valuesRaw.Count}" });
                                continue;
                            }

                            SetCatalogWarehouseSyncState(s => s with { Message = $"Write values for attribute #{attr.AttributeId} | {valuesRaw.Count}" });
                            var tuples = valuesRaw.Select(v => (v.Id, v.Value, string.IsNullOrWhiteSpace(v.Zh) ? null : v.Zh)).ToList();
                            lock (_warehouseDbWriteLock)
                            {
                                _localCacheRepository.UpsertAttributeValuesPool(attr.AttributeId, tuples);
                                _localCacheRepository.ReplaceCategoryAttributeValueLimits(row.TypeId, attr.AttributeId, valuesRaw.Select(v => v.Id).ToHashSet());
                            }
                        }

                        lock (_warehouseDbWriteLock)
                        {
                            _localCacheRepository.MarkTypeSyncCheckpoint(row.TypeId, attributesDone: true, valuesDone: true, null);
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (_warehouseDbWriteLock)
                        {
                            _localCacheRepository.MarkTypeSyncCheckpoint(
                                row.TypeId,
                                attributesDone: true,
                                valuesDone: false,
                                ex.Message);
                        }
                        Interlocked.Increment(ref failed);
                    }
                    finally
                    {
                        Interlocked.Increment(ref totalCompleted);
                        completed = totalCompleted;
                        SetCatalogWarehouseSyncState(s => s with
                        {
                            Completed = totalCompleted,
                            Failed = failed
                        });
                    }
                });

            if (pendingTypes.Count == 0 && valueTypes.Count == 0)
            {
                SetCatalogWarehouseSyncState(s => s with
                {
                    Running = false,
                    Total = 0,
                    Completed = 0,
                    Failed = failed,
                    Current = string.Empty,
                    Message = "Already up-to-date.",
                    CompletedAt = DateTimeOffset.UtcNow
                });
                return;
            }

            SetCatalogWarehouseSyncState(s => s with
            {
                Current = "STEP 4/4",
                Message = "Normalize value scope..."
            });
            var watermark = _localCacheRepository.GetWarehouseValuesWatermark();
            var normalizedWatermark = _appSettingRepository.Get("ozon.catalog.warehouse.step4.watermark") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(watermark) && string.Equals(watermark, normalizedWatermark, StringComparison.Ordinal))
            {
                SetCatalogWarehouseSyncState(s => s with
                {
                    Current = "STEP 4/4",
                    Message = "Normalize skipped (no new value changes)."
                });
            }
            else
            {
                var scopeStats = NormalizeAttributeValueScope();
                _appSettingRepository.Set("ozon.catalog.warehouse.step4.watermark", watermark);
                SetCatalogWarehouseSyncState(s => s with
                {
                    Current = "STEP 4/4",
                    Message = $"Scope normalized: global {scopeStats.GlobalConsistent}, scoped {scopeStats.CategoryScoped}, unresolved {scopeStats.Unresolved}"
                });
            }

            SetCatalogWarehouseSyncState(s => s with
            {
                Running = false,
                Total = totalWork,
                Completed = totalCompleted,
                Failed = failed,
                Current = string.Empty,
                Message = $"Sync done: Type {totalCompleted}/{totalWork}, failed {failed}",
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
        catch (Exception ex)
        {
            SetCatalogWarehouseSyncState(s => s with
            {
                Running = false,
                Completed = completed,
                Failed = failed + 1,
                Current = string.Empty,
                Message = $"Sync failed: {ex.Message}",
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
    }

    private void EnsureCatalogWarehouseMigrationCleaned()
    {
        const string flagKey = "ozon.catalog.warehouse.v2.cleaned";
        if (string.Equals(_appSettingRepository.Get(flagKey), "1", StringComparison.Ordinal))
        {
            return;
        }

        _localCacheRepository.ResetCatalogWarehouseData(clearLegacy: true);
        TryDeleteFileSafe(CategoryAttrCatalogCachePath);
        TryDeleteFileSafe(CategoryAttrValuesCachePath);
        _appSettingRepository.Set(flagKey, "1");
    }

    private static void TryDeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignore cleanup errors
        }
    }

    private void BuildWarehouseTreeRows(
        IReadOnlyList<CategoryNodeDto> roots,
        List<(long CategoryId, long? ParentCategoryId, string Name, string? NameZh, bool Disabled, string Path)> categories,
        List<(long TypeId, long CategoryId, string Name, string? NameZh, bool Disabled, string Path)> types)
    {
        void Walk(CategoryNodeDto node, long? parentId, List<string> path)
        {
            var nextPath = new List<string>(path) { node.Name };
            var pathText = string.Join(" / ", nextPath);
            categories.Add((node.Id, parentId, node.Name, node.NameZh, false, pathText));
            foreach (var type in node.TypeChildren)
            {
                var typePath = string.Join(" / ", nextPath.Append(type.Name));
                types.Add((type.Id, node.Id, type.Name, type.NameZh, false, typePath));
            }
            foreach (var child in node.CategoryChildren)
            {
                Walk(child, node.Id, nextPath);
            }
        }

        foreach (var root in roots)
        {
            Walk(root, null, new List<string>());
        }
    }

    private static bool ShouldSkipAttributeValueSync(string name)
    {
        var text = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (text.Contains("brand") || text.Contains("бренд") || text.Contains("品牌")) return true;
        if (text.Contains("description") || text.Contains("опис") || text.Contains("富内容")) return true;
        if (text.Contains("text") || text.Contains("текст")) return true;
        return false;
    }

    private static bool ShouldSkipAttributeValueSync(long attributeId, string name, bool isDictionary)
    {
        if (!isDictionary) return true;
        if (KnownNonValueAttributeIds.Contains(attributeId)) return true;
        return ShouldSkipAttributeValueSync(name);
    }

    private async Task<List<DictionaryValueDef>> FetchAttributeValuesDirectAsync(OzonAccount account, long categoryId, long typeId, long attributeId)
    {
        var body = new JsonObject
        {
            ["description_category_id"] = categoryId,
            ["type_id"] = typeId,
            ["attribute_id"] = attributeId,
            ["language"] = "DEFAULT",
            ["limit"] = 200,
            ["last_value_id"] = 0
        };
        using var response = await PostAttributeValuesAsync(account, body.ToJsonString());
        if (!response.IsSuccessStatusCode)
        {
            var raw = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"attribute_values_request_failed:{(int)response.StatusCode}:{raw}");
        }
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        if (!TryGetProperty(doc.RootElement, "result", out var result) || result.ValueKind != JsonValueKind.Array)
        {
            return new List<DictionaryValueDef>();
        }

        var output = new List<DictionaryValueDef>();
        foreach (var row in result.EnumerateArray())
        {
            var idText = GetString(row, "id");
            var value = GetString(row, "value");
            if (!long.TryParse(idText, out var id)) continue;
            if (string.IsNullOrWhiteSpace(value)) continue;
            output.Add(new DictionaryValueDef(id, value.Trim(), string.Empty));
        }
        return output;
    }

    private (int GlobalConsistent, int CategoryScoped, int Unresolved) NormalizeAttributeValueScope()
    {
        var attrIds = _localCacheRepository.GetAttributeIdsWithCategoryLimits();
        var globalConsistent = 0;
        var categoryScoped = 0;
        var unresolved = 0;
        foreach (var attrId in attrIds)
        {
            var allTypeIds = _localCacheRepository.GetTypeIdsByAttribute(attrId);
            if (allTypeIds.Count <= 1)
            {
                globalConsistent++;
                _localCacheRepository.ClearCategoryValueLimitsForAttribute(attrId);
                continue;
            }

            var sets = _localCacheRepository.GetTypeValueSetsByAttribute(attrId);
            if (sets.Count != allTypeIds.Count)
            {
                unresolved++;
                continue;
            }

            var setsByType = sets.ToDictionary(x => x.TypeId, x => x.ValueIds);
            if (allTypeIds.Any(typeId => !setsByType.TryGetValue(typeId, out var valueIds) || valueIds.Count == 0))
            {
                unresolved++;
                continue;
            }

            var firstSet = setsByType[allTypeIds[0]];
            var allEqual = allTypeIds.All(typeId => setsByType[typeId].SetEquals(firstSet));
            if (allEqual)
            {
                globalConsistent++;
                _localCacheRepository.ClearCategoryValueLimitsForAttribute(attrId);
            }
            else
            {
                categoryScoped++;
            }
        }

        return (globalConsistent, categoryScoped, unresolved);
    }

    private void SetCatalogWarehouseSyncState(Func<CatalogWarehouseSyncState, CatalogWarehouseSyncState> mutator)
    {
        lock (_catalogWarehouseSyncLock)
        {
            _catalogWarehouseSyncState = mutator(_catalogWarehouseSyncState);
        }
    }

    private async Task BuildCategoryAttrCatalogAsync(bool forceRefresh, bool updateOnly, bool fullCompare)
    {
        try
        {
            SetCatalogState(s => s with
            {
                Running = true,
                ForceRefresh = forceRefresh,
                UpdateOnly = updateOnly,
                FullCompare = fullCompare,
                Message = updateOnly ? "?????????..." : "??????????...",
                StartedAt = DateTimeOffset.UtcNow,
                CompletedAt = null,
                Total = 0,
                Completed = 0,
                Failed = 0,
                AddedCategories = 0,
                AddedAttributes = 0
            });

            var tree = await LoadCategoryTreeAsync(forceRefresh) ?? throw new InvalidOperationException("category_tree_not_ready");
            var roots = ParseCategoryRoots(tree);
            var pairs = CollectCategoryTypePairs(roots)
                .Where(x => x.TypeId.HasValue && x.TypeId.Value > 0)
                .GroupBy(x => x.TypeId!.Value)
                .Select(g => g.First())
                .ToList();
            SetCatalogState(s => s with
            {
                Total = pairs.Count,
                Message = updateOnly ? $"??? {pairs.Count} ???" : $"???? {pairs.Count} ???"
            });

            var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
            var catalogRoot = new JsonObject();
            var entries = new JsonObject();
            var errors = new JsonArray();
            var processed = 0;
            var failed = 0;
            var addedCategories = 0;
            var addedAttributes = 0;
            var startIndex = 0;

            if (updateOnly && CacheExists(CategoryAttrCatalogCachePath))
            {
                try
                {
                    catalogRoot = JsonNode.Parse(await ReadTextWithRetryAsync(CategoryAttrCatalogCachePath, Encoding.UTF8)) as JsonObject ?? new JsonObject();
                    var resumePending = ReadBoolFromNode(catalogRoot["resumePending"]);
                    var savedMode = ReadStringFromNode(catalogRoot["mode"]);
                    var savedTotal = ReadLongFromNode(catalogRoot["total"]);
                    var savedCompleted = ReadLongFromNode(catalogRoot["completed"]);
                    var savedFailed = ReadLongFromNode(catalogRoot["failed"]);
                    var savedAddedCategories = ReadLongFromNode(catalogRoot["addedCategories"]);
                    var savedAddedAttributes = ReadLongFromNode(catalogRoot["addedAttributes"]);
                    var canResume = resumePending
                        && string.Equals(savedMode, "update", StringComparison.OrdinalIgnoreCase)
                        && (!savedTotal.HasValue || savedTotal.Value == pairs.Count)
                        && savedCompleted.HasValue
                        && savedCompleted.Value > 0;
                    if (canResume)
                    {
                        startIndex = (int)Math.Min(savedCompleted!.Value, pairs.Count);
                        processed = startIndex;
                        failed = (int)Math.Max(0, savedFailed ?? 0);
                        addedCategories = (int)Math.Max(0, savedAddedCategories ?? 0);
                        addedAttributes = (int)Math.Max(0, savedAddedAttributes ?? 0);
                        SetCatalogState(s => s with
                        {
                            Completed = processed,
                            Failed = failed,
                            AddedCategories = addedCategories,
                            AddedAttributes = addedAttributes,
                            Message = $"?????? {startIndex}/{pairs.Count} ??"
                        });
                    }
                }
                catch
                {
                    catalogRoot = new JsonObject();
                }
            }

            for (var index = startIndex; index < pairs.Count; index++)
            {
                var pair = pairs[index];
                try
                {
                    SetCatalogState(s => s with
                    {
                        Current = $"type:{pair.TypeId?.ToString() ?? "0"}",
                        Message = $"{(updateOnly ? "??" : "???")} {pair.Path}"
                    });

                    var typeId0 = pair.TypeId ?? 0;
                    var hasSqlAttrs = _localCacheRepository.HasCategoryAttributes(pair.CategoryId, typeId0);
                    if (updateOnly && !fullCompare && hasSqlAttrs)
                    {
                        processed++;
                        SetCatalogState(s => s with
                        {
                            Current = $"type:{pair.TypeId?.ToString() ?? "0"}",
                            Message = $"?????SQL???? {pair.Path}",
                            Completed = processed,
                            Failed = failed,
                            AddedCategories = addedCategories,
                            AddedAttributes = addedAttributes
                        });
                        await SaveCategoryAttrCatalogSnapshotAsync(
                            catalogRoot,
                            entries,
                            errors,
                            updateOnly,
                            pairs.Count,
                            processed,
                            failed,
                            addedCategories,
                            addedAttributes,
                            resumePending: true,
                            resumeIndex: processed);
                        continue;
                    }

                    var existingAttrIds = _localCacheRepository.GetCategoryAttributes(pair.CategoryId, typeId0)
                        .Select(x => Convert.ToInt64(x["id"] ?? 0L))
                        .Where(x => x > 0)
                        .ToHashSet();

                    var defsRaw = await LoadCategoryAttributeDefsAsync(account, pair.CategoryId, pair.TypeId);
                    var defs = defsRaw
                        .GroupBy(x => x.Id)
                        .Select(g =>
                        {
                            var first = g.First();
                            var isRequired = g.Any(x => x.IsRequired);
                            var isCollection = g.Any(x => x.IsCollection);
                            var isDictionary = g.Any(x => x.IsDictionary);
                            return first with
                            {
                                IsRequired = isRequired,
                                IsCollection = isCollection,
                                IsDictionary = isDictionary
                            };
                        })
                        .ToList();
                    var attrNameMap = await GetCachedOrTranslatedTextMapAsync(defs.Select(x => x.Name).Distinct(StringComparer.Ordinal).ToList());
                    var pathMap = await GetCachedOrTranslatedTextMapAsync(new[] { pair.Path });
                    var pathZh = pathMap.TryGetValue(pair.Path, out var pathZhText) ? pathZhText : pair.Path;
                    _localCacheRepository.UpsertTranslations(attrNameMap);
                    _localCacheRepository.UpsertTranslations(pathMap);

                    _localCacheRepository.UpsertCategoryAttributes(
                        pair.CategoryId,
                        typeId0,
                        defs.Select(def =>
                        {
                            attrNameMap.TryGetValue(def.Name, out var nameZh);
                            return (def.Id, def.Name, nameZh, def.IsRequired, def.IsCollection, def.IsDictionary);
                        }).ToList());

                    if (updateOnly)
                    {
                        if (!hasSqlAttrs) addedCategories++;
                        addedAttributes += defs.Count(def => !existingAttrIds.Contains(def.Id));
                    }

                    processed++;
                }
                catch (Exception ex)
                {
                    failed++;
                    if (errors.Count < 200)
                    {
                        errors.Add(new JsonObject
                        {
                            ["typeId"] = pair.TypeId,
                            ["path"] = pair.Path,
                            ["error"] = ex.Message
                        });
                    }
                }

                SetCatalogState(s => s with
                {
                    Completed = processed,
                    Failed = failed,
                    AddedCategories = addedCategories,
                    AddedAttributes = addedAttributes
                });

                await SaveCategoryAttrCatalogSnapshotAsync(
                    catalogRoot,
                    entries,
                    errors,
                    updateOnly,
                    pairs.Count,
                    processed,
                    failed,
                    addedCategories,
                    addedAttributes,
                    resumePending: true,
                    resumeIndex: processed);
            }

            if (!updateOnly)
            {
                catalogRoot = new JsonObject();
            }
            await SaveCategoryAttrCatalogSnapshotAsync(
                catalogRoot,
                entries,
                errors,
                updateOnly,
                pairs.Count,
                processed,
                failed,
                addedCategories,
                addedAttributes,
                resumePending: false,
                resumeIndex: processed);

            SetCatalogState(s => s with
            {
                Running = false,
                Completed = processed,
                Failed = failed,
                AddedCategories = addedCategories,
                AddedAttributes = addedAttributes,
                Message = updateOnly
                    ? $"????????? {addedCategories}????? {addedAttributes}??? {failed}"
                    : $"???????? {processed}??? {failed}",
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
        catch (Exception ex)
        {
            SetCatalogState(s => s with
            {
                Running = false,
                Message = $"{(updateOnly ? "??" : "???")}??: {ex.Message}",
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
    }

    private static JsonObject BuildCatalogAttributeItem(CategoryAttributeDef def, string? nameZh = null)
    {
        return new JsonObject
        {
            ["id"] = def.Id,
            ["name"] = def.Name,
            ["nameZh"] = string.IsNullOrWhiteSpace(nameZh) ? def.Name : nameZh.Trim(),
            ["isRequired"] = def.IsRequired,
            ["isCollection"] = def.IsCollection,
            ["isDictionary"] = def.IsDictionary,
            // Catalog init/update only stores metadata and translation.
            // Actual dictionary values are fetched by "属性值预缓存".
            ["values"] = new JsonArray()
        };
    }

    private async Task SaveCategoryAttrCatalogSnapshotAsync(
        JsonObject catalogRoot,
        JsonObject entries,
        JsonArray errors,
        bool updateOnly,
        int total,
        int completed,
        int failed,
        int addedCategories,
        int addedAttributes,
        bool resumePending,
        int resumeIndex)
    {
        catalogRoot["generatedAt"] = DateTimeOffset.UtcNow.ToString("O");
        catalogRoot["mode"] = updateOnly ? "update" : "init";
        catalogRoot["total"] = total;
        catalogRoot["completed"] = completed;
        catalogRoot["failed"] = failed;
        catalogRoot["addedCategories"] = addedCategories;
        catalogRoot["addedAttributes"] = addedAttributes;
        // SQL is now the primary storage for category attributes.
        // Keep snapshot lightweight to avoid large document rewrites.
        catalogRoot["entries"] = new JsonObject();
        catalogRoot["errors"] = errors;
        catalogRoot["resumePending"] = resumePending;
        catalogRoot["resumeIndex"] = Math.Max(0, resumeIndex);

        Directory.CreateDirectory(Path.GetDirectoryName(CategoryAttrCatalogCachePath)!);
                await WriteTextWithRetryAsync(CategoryAttrCatalogCachePath, catalogRoot.ToJsonString(), Encoding.UTF8);
    }

    private async Task BuildAttributeValuesCacheAsync(bool forceRefresh, bool fullCompare)
    {
        try
        {
            var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
            SetAttrValuePrewarmState(s => s with { FullCompare = fullCompare });

            var tree = await LoadCategoryTreeAsync(false) ?? throw new InvalidOperationException("category_tree_not_ready");
            var roots = ParseCategoryRoots(tree);
            var pairs = CollectCategoryTypePairs(roots)
                .Where(x => x.TypeId.HasValue && x.TypeId.Value > 0)
                .GroupBy(x => x.TypeId!.Value)
                .Select(g => g.First())
                .ToList();
            if (pairs.Count == 0)
            {
                SetAttrValuePrewarmState(s => s with
                {
                    Running = false,
                    Message = "???????????????????",
                    CompletedAt = DateTimeOffset.UtcNow
                });
                return;
            }

            var jobs = new List<AttrValuePrewarmJob>();
            var scanTotal = pairs.Count;
            var scanCompleted = 0;
            foreach (var pair in pairs)
            {
                scanCompleted++;
                SetAttrValuePrewarmState(s => s with
                {
                    Current = pair.Path,
                    Message = $"?????? {scanCompleted}/{scanTotal}"
                });

                var typeId0 = pair.TypeId ?? 0;
                var attrs = _localCacheRepository.GetCategoryAttributes(pair.CategoryId, typeId0);
                var needFetchDefs = fullCompare || attrs.Count == 0;
                if (needFetchDefs)
                {
                    List<CategoryAttributeDef> defs;
                    try
                    {
                        var defsRaw = await LoadCategoryAttributeDefsAsync(account, pair.CategoryId, pair.TypeId);
                        defs = defsRaw
                            .GroupBy(x => x.Id)
                            .Select(g =>
                            {
                                var first = g.First();
                                var isRequired = g.Any(x => x.IsRequired);
                                var isCollection = g.Any(x => x.IsCollection);
                                var isDictionary = g.Any(x => x.IsDictionary);
                                return first with
                                {
                                    IsRequired = isRequired,
                                    IsCollection = isCollection,
                                    IsDictionary = isDictionary
                                };
                            })
                            .ToList();
                    }
                    catch
                    {
                        defs = new List<CategoryAttributeDef>();
                    }

                    if (defs.Count > 0)
                    {
                        var attrNameMap = await GetCachedOrTranslatedTextMapAsync(defs.Select(x => x.Name).Distinct(StringComparer.Ordinal).ToList());
                        _localCacheRepository.UpsertTranslations(attrNameMap);
                        _localCacheRepository.UpsertCategoryAttributes(
                            pair.CategoryId,
                            typeId0,
                            defs.Select(def =>
                            {
                                attrNameMap.TryGetValue(def.Name, out var nameZh);
                                return (def.Id, def.Name, nameZh, def.IsRequired, def.IsCollection, def.IsDictionary);
                            }).ToList());
                        attrs = _localCacheRepository.GetCategoryAttributes(pair.CategoryId, typeId0);
                    }
                }

                foreach (var item in attrs)
                {
                    var attrId = Convert.ToInt64(item.TryGetValue("id", out var idObj) ? idObj ?? 0L : 0L);
                    var isDictionary = Convert.ToBoolean(item.TryGetValue("isDictionary", out var dObj) ? dObj ?? false : false);
                    var isCollection = Convert.ToBoolean(item.TryGetValue("isCollection", out var cObj) ? cObj ?? false : false);
                    if (attrId <= 0 || (!isDictionary && !isCollection)) continue;
                    jobs.Add(new AttrValuePrewarmJob(pair.CategoryId, pair.TypeId, attrId, pair.Path));
                }
            }

            var uniqueJobs = jobs
                .GroupBy(x => x.AttributeId)
                .Select(x => x.First())
                .ToList();

            var total = uniqueJobs.Count;
            var completed = 0;
            var failed = 0;
            var skipped = 0;
            SetAttrValuePrewarmState(s => s with
            {
                Total = total,
                Completed = 0,
                Failed = 0,
                Skipped = 0,
                Current = string.Empty,
                Message = total == 0 ? "?????????????" : "????????"
            });
            if (total == 0)
            {
                SetAttrValuePrewarmState(s => s with
                {
                    Running = false,
                    CompletedAt = DateTimeOffset.UtcNow
                });
                return;
            }

            foreach (var job in uniqueJobs)
            {
                SetAttrValuePrewarmState(s => s with
                {
                    Current = $"{job.Path} | attr #{job.AttributeId}",
                    Completed = completed,
                    Failed = failed,
                    Skipped = skipped
                });

                if (!forceRefresh)
                {
                    var cached = _localCacheRepository.GetAttributeValues(job.AttributeId);
                    if (cached.Count > 0)
                    {
                        skipped++;
                        completed++;
                        SetAttrValuePrewarmState(s => s with
                        {
                            Completed = completed,
                            Failed = failed,
                            Skipped = skipped
                        });
                        continue;
                    }
                }

                try
                {
                    await LoadAttributeValuesAsync(
                        account,
                        job.CategoryId,
                        job.TypeId,
                        job.AttributeId,
                        forceRefresh,
                        step =>
                        {
                            SetAttrValuePrewarmState(s => s with
                            {
                                Current = $"{job.Path} | attr #{job.AttributeId}",
                                Completed = completed,
                                Failed = failed,
                                Skipped = skipped,
                                Message = $"?????? | {step}"
                            });
                        });
                }
                catch
                {
                    failed++;
                }
                finally
                {
                    completed++;
                }
            }

            SetAttrValuePrewarmState(s => s with
            {
                Message = $"????????????????... {completed}/{total}"
            });
            var backfilledCount = await BackfillMissingAttributeValueTranslationsAsync(step =>
            {
                SetAttrValuePrewarmState(s => s with
                {
                    Current = string.Empty,
                    Completed = completed,
                    Failed = failed,
                    Skipped = skipped,
                    Message = $"?????????????? | {step}"
                });
            });

            SetAttrValuePrewarmState(s => s with
            {
                Running = false,
                Completed = completed,
                Failed = failed,
                Skipped = skipped,
                Current = string.Empty,
                Message = $"??????????? {completed - failed}??? {failed}??? {skipped}????? {backfilledCount}",
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
        catch (Exception ex)
        {
            SetAttrValuePrewarmState(s => s with
            {
                Running = false,
                Message = $"????????: {ex.Message}",
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
    }

    private async Task<int> BackfillMissingAttributeValueTranslationsAsync(Action<string>? progress = null)
    {
        var pendingTexts = _localCacheRepository.GetMissingAttributeValueTerms()
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (pendingTexts.Count == 0)
        {
            return 0;
        }

        var modelSettings = (JsonElement)JsonSerializer.SerializeToElement(GetModelSettings());
        var apiBase = modelSettings.GetProperty("apiBase").GetString() ?? DefaultModelApiBase;
        var apiKey = modelSettings.GetProperty("apiKey").GetString() ?? DefaultModelApiKey;
        var model = modelSettings.GetProperty("model").GetString() ?? DefaultModelName;
        var hasModel = !string.IsNullOrWhiteSpace(apiBase) && !string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(model);

        var total = pendingTexts.Count;
        var done = 0;
        var patchedCount = 0;

        foreach (var chunk in Chunk(pendingTexts, 25))
        {
            Dictionary<string, string> translatedChunk;
            if (!hasModel)
            {
                translatedChunk = chunk.ToDictionary(x => x, x => x, StringComparer.Ordinal);
            }
            else
            {
                translatedChunk = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, chunk);
            }

            _localCacheRepository.UpsertTranslations(translatedChunk);
            patchedCount += _localCacheRepository.FillMissingAttributeValueZh(translatedChunk);

            done += chunk.Count;
            progress?.Invoke($"{done}/{total}, saved");
        }

        progress?.Invoke($"Done, patched {patchedCount}");
        return patchedCount;
    }

    private void SetAttrValuePrewarmState(Func<AttrValuePrewarmState, AttrValuePrewarmState> update)
    {
        lock (_attrValuePrewarmLock)
        {
            _attrValuePrewarmState = update(_attrValuePrewarmState);
        }
    }

    private void SetLocalZhBackfillState(Func<LocalZhBackfillState, LocalZhBackfillState> update)
    {
        lock (_localZhBackfillLock)
        {
            _localZhBackfillState = update(_localZhBackfillState);
        }
    }

    private static long? ReadLongFromNode(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<long>(out var longValue)) return longValue;
        if (value.TryGetValue<int>(out var intValue)) return intValue;
        if (value.TryGetValue<string>(out var text) && long.TryParse(text, out var parsed)) return parsed;
        return null;
    }

    private static string? ReadStringFromNode(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        return null;
    }

    private static bool ReadBoolFromNode(JsonNode? node)
    {
        if (node is not JsonValue value) return false;
        if (value.TryGetValue<bool>(out var b)) return b;
        if (value.TryGetValue<int>(out var i)) return i != 0;
        if (value.TryGetValue<long>(out var l)) return l != 0;
        if (value.TryGetValue<string>(out var s))
        {
            if (bool.TryParse(s, out var sb)) return sb;
            if (int.TryParse(s, out var si)) return si != 0;
        }
        return false;
    }

    private async Task<string> ReadTextWithRetryAsync(string path, Encoding encoding, int retries = 8)
    {
        var docKey = MapCachePathToDocKey(path);
        if (!string.IsNullOrWhiteSpace(docKey))
        {
            var json = _localCacheRepository.GetDocument(docKey!);
            if (!string.IsNullOrWhiteSpace(json))
            {
                return json;
            }
        }

        for (var attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                var text = await File.ReadAllTextAsync(path, encoding);
                if (!string.IsNullOrWhiteSpace(docKey) && !string.IsNullOrWhiteSpace(text))
                {
                    _localCacheRepository.UpsertDocument(docKey!, text);
                }
                return text;
            }
            catch (IOException) when (attempt < retries - 1)
            {
                await Task.Delay(120 * (attempt + 1));
            }
        }
        var last = await File.ReadAllTextAsync(path, encoding);
        if (!string.IsNullOrWhiteSpace(docKey) && !string.IsNullOrWhiteSpace(last))
        {
            _localCacheRepository.UpsertDocument(docKey!, last);
        }
        return last;
    }

    private string ReadTextWithRetry(string path, Encoding encoding, int retries = 8)
    {
        var docKey = MapCachePathToDocKey(path);
        if (!string.IsNullOrWhiteSpace(docKey))
        {
            var json = _localCacheRepository.GetDocument(docKey!);
            if (!string.IsNullOrWhiteSpace(json))
            {
                return json;
            }
        }

        for (var attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                var text = File.ReadAllText(path, encoding);
                if (!string.IsNullOrWhiteSpace(docKey) && !string.IsNullOrWhiteSpace(text))
                {
                    _localCacheRepository.UpsertDocument(docKey!, text);
                }
                return text;
            }
            catch (IOException) when (attempt < retries - 1)
            {
                Thread.Sleep(120 * (attempt + 1));
            }
        }
        var last = File.ReadAllText(path, encoding);
        if (!string.IsNullOrWhiteSpace(docKey) && !string.IsNullOrWhiteSpace(last))
        {
            _localCacheRepository.UpsertDocument(docKey!, last);
        }
        return last;
    }

    private async Task WriteTextWithRetryAsync(string path, string content, Encoding encoding, int retries = 8)
    {
        var docKey = MapCachePathToDocKey(path);
        if (!string.IsNullOrWhiteSpace(docKey))
        {
            _localCacheRepository.UpsertDocument(docKey!, content);
            return;
        }

        for (var attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                await File.WriteAllTextAsync(path, content, encoding);
                return;
            }
            catch (IOException) when (attempt < retries - 1)
            {
                await Task.Delay(120 * (attempt + 1));
            }
        }
        await File.WriteAllTextAsync(path, content, encoding);
    }

    private void WriteTextWithRetry(string path, string content, Encoding encoding, int retries = 8)
    {
        var docKey = MapCachePathToDocKey(path);
        if (!string.IsNullOrWhiteSpace(docKey))
        {
            _localCacheRepository.UpsertDocument(docKey!, content);
            return;
        }

        for (var attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                File.WriteAllText(path, content, encoding);
                return;
            }
            catch (IOException) when (attempt < retries - 1)
            {
                Thread.Sleep(120 * (attempt + 1));
            }
        }
        File.WriteAllText(path, content, encoding);
    }

    private bool CacheExists(string path)
    {
        var docKey = MapCachePathToDocKey(path);
        if (!string.IsNullOrWhiteSpace(docKey))
        {
            return _localCacheRepository.DocumentExists(docKey!);
        }
        return File.Exists(path);
    }

    private static string? MapCachePathToDocKey(string path)
    {
        if (string.Equals(path, CategoryTreeCachePath, StringComparison.OrdinalIgnoreCase)) return "ozon_category_tree_full";
        if (string.Equals(path, CategoryAttrCatalogCachePath, StringComparison.OrdinalIgnoreCase)) return "ozon_category_attr_catalog";
        if (string.Equals(path, CategoryAttrValuesCachePath, StringComparison.OrdinalIgnoreCase)) return "ozon_attribute_values_cache";
        return null;
    }

    private void SetCatalogState(Func<CatalogInitState, CatalogInitState> update)
    {
        lock (_catalogInitLock)
        {
            _catalogInitState = update(_catalogInitState);
        }
    }

    private static List<CategoryTypePair> CollectCategoryTypePairs(IReadOnlyList<CategoryNodeDto> roots)
    {
        var result = new List<CategoryTypePair>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Walk(CategoryNodeDto node, List<string> path)
        {
            var nextPath = new List<string>(path) { node.Name };
            if (node.TypeChildren.Count > 0)
            {
                foreach (var type in node.TypeChildren)
                {
                    var key = $"{node.Id}:{type.Id}";
                    if (seen.Add(key))
                    {
                        result.Add(new CategoryTypePair(node.Id, type.Id, string.Join(" / ", nextPath.Append(type.Name))));
                    }
                }
            }
            else
            {
                var key = $"{node.Id}:0";
                if (seen.Add(key))
                {
                    result.Add(new CategoryTypePair(node.Id, null, string.Join(" / ", nextPath)));
                }
            }

            foreach (var child in node.CategoryChildren)
            {
                Walk(child, nextPath);
            }
        }

        foreach (var root in roots)
        {
            Walk(root, new List<string>());
        }
        return result;
    }

    private JsonNode? TryLoadCategoryTreeFromDisk()
    {
        try
        {
            var sqlTree = _localCacheRepository.BuildCategoryTreeDocument();
            if (sqlTree is not null)
            {
                return sqlTree;
            }

            if (!CacheExists(CategoryTreeCachePath))
            {
                return null;
            }

            var content = ReadTextWithRetry(CategoryTreeCachePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(content))
            {
                return null;
            }

            return JsonNode.Parse(content);
        }
        catch
        {
            return null;
        }
    }

    private static List<CategoryNodeDto> ParseCategoryRoots(JsonNode tree)
    {
        var list = ResolveCategoryArray(tree);
        return ParseCategoryNodes(list);
    }

    private void SyncCategoryTreeToSql(JsonNode tree)
    {
        var roots = ParseCategoryRoots(tree);
        void Walk(CategoryNodeDto node, long? parentId)
        {
            _localCacheRepository.UpsertCategoryNode(node.Id, parentId, node.Name, node.NameZh, false);
            foreach (var type in node.TypeChildren)
            {
                _localCacheRepository.UpsertTypeNode(type.Id, node.Id, type.Name, type.NameZh, false);
            }
            foreach (var child in node.CategoryChildren)
            {
                Walk(child, node.Id);
            }
        }

        foreach (var root in roots)
        {
            Walk(root, null);
        }
    }

    private static JsonArray ResolveCategoryArray(JsonNode? node)
    {
        if (node is JsonArray arr) return arr;
        if (node is not JsonObject obj) return new JsonArray();

        if (obj["result"] is JsonArray resultArr) return resultArr;
        if (obj["data"] is JsonArray dataArr) return dataArr;
        if (obj["items"] is JsonArray itemsArr) return itemsArr;
        if (obj["result"] is JsonObject resultObj && resultObj["items"] is JsonArray resultItems) return resultItems;
        if (obj["data"] is JsonObject dataObj && dataObj["items"] is JsonArray dataItems) return dataItems;
        if (obj["items"] is JsonObject itemsObj && itemsObj["items"] is JsonArray nestedItems) return nestedItems;
        return new JsonArray();
    }

    private static List<CategoryNodeDto> ParseCategoryNodes(JsonArray array)
    {
        var output = new List<CategoryNodeDto>();
        foreach (var item in array)
        {
            if (item is not JsonObject obj) continue;
            var categoryId = ReadLong(obj, "description_category_id", "descriptionCategoryId", "category_id", "categoryId", "id");
            if (categoryId is null) continue;
            var name = ReadString(obj, "category_name", "categoryName", "name", "title", "label") ?? categoryId.Value.ToString();
            var nameZh = ReadString(obj, "category_name_zh", "categoryNameZh", "name_zh", "nameZh");
            var children = obj["children"] as JsonArray ?? new JsonArray();
            var parsedChildren = ParseCategoryNodes(children);
            var parsedTypes = ParseTypeNodes(children);

            output.Add(new CategoryNodeDto
            {
                Id = categoryId.Value,
                Name = name,
                NameZh = string.IsNullOrWhiteSpace(nameZh) ? null : nameZh.Trim(),
                CategoryChildren = parsedChildren,
                TypeChildren = parsedTypes
            });
        }
        return output;
    }

    private static List<TypeNodeDto> ParseTypeNodes(JsonArray array)
    {
        var output = new List<TypeNodeDto>();
        foreach (var item in array)
        {
            if (item is not JsonObject obj) continue;
            var typeId = ReadLong(obj, "type_id", "typeId");
            if (typeId is not null)
            {
                var name = ReadString(obj, "type_name", "typeName", "name", "title", "label") ?? typeId.Value.ToString();
                var nameZh = ReadString(obj, "type_name_zh", "typeNameZh", "name_zh", "nameZh");
                output.Add(new TypeNodeDto { Id = typeId.Value, Name = name, NameZh = string.IsNullOrWhiteSpace(nameZh) ? null : nameZh.Trim() });
            }
        }
        return output;
    }

    private static long? ReadLong(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            var node = obj[key];
            if (node is null) continue;
            if (node is JsonValue value)
            {
                if (value.TryGetValue<long>(out var l)) return l;
                if (value.TryGetValue<int>(out var i)) return i;
                if (value.TryGetValue<string>(out var s) && long.TryParse(s, out var parsed)) return parsed;
            }
        }
        return null;
    }

    private static string? ReadString(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            var node = obj[key];
            if (node is null) continue;
            if (node is JsonValue value && value.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
            {
                return s.Trim();
            }
        }
        return null;
    }

    private static List<TypeNodeDto> CollectTypeLeaves(CategoryNodeDto node)
    {
        var output = new List<TypeNodeDto>();
        CollectTypeLeavesCore(node, output);
        return output;
    }

    private static void CollectTypeLeavesCore(CategoryNodeDto node, List<TypeNodeDto> output)
    {
        if (node.TypeChildren.Count > 0)
        {
            output.AddRange(node.TypeChildren);
        }

        foreach (var child in node.CategoryChildren)
        {
            CollectTypeLeavesCore(child, output);
        }
    }

    private async Task<CategoryNodeDto> SelectBestCategoryNodeAsync(
        string apiBase,
        string apiKey,
        string model,
        string levelLabel,
        IReadOnlyList<CategoryNodeDto> candidates,
        string productText,
        IReadOnlyList<string> parentPath)
    {
        if (candidates.Count == 0) throw new InvalidOperationException($"{levelLabel}_empty");
        var candidateLines = string.Join("\n", candidates.Select(x => $"{x.Id}|{x.Name}"));
        var parentText = parentPath.Count == 0 ? "无" : string.Join(" / ", parentPath);
        var prompt =
            "你是 Ozon 类目路由助手。根据商品信息从候选类目中选择最匹配的一项。\n" +
            "只输出 JSON：{\"id\":12345}，禁止输出解释。\n" +
            $"当前层级: {levelLabel}\n" +
            $"上级路径: {parentText}\n" +
            $"商品信息:\n{productText}\n" +
            $"候选:\n{candidateLines}\n";

        var output = await TestModelChatAsync(apiBase, apiKey, model, prompt);
        var pickedId = TryExtractIdFromModelOutput(output);
        if (pickedId is not null)
        {
            var matched = candidates.FirstOrDefault(x => x.Id == pickedId.Value);
            if (matched is not null) return matched;
        }

        return candidates[0];
    }

    private async Task<TypeNodeDto> SelectBestTypeNodeAsync(
        string apiBase,
        string apiKey,
        string model,
        IReadOnlyList<TypeNodeDto> candidates,
        string productText,
        IReadOnlyList<string> parentPath)
    {
        if (candidates.Count == 0) throw new InvalidOperationException("type_candidates_empty");
        var candidateLines = string.Join("\n", candidates.Select(x => $"{x.Id}|{x.Name}"));
        var parentText = parentPath.Count == 0 ? "无" : string.Join(" / ", parentPath);
        var prompt =
            "你是 Ozon 类目路由助手。请从候选 type_name 中选出最匹配的一项。\n" +
            "只输出 JSON：{\"id\":12345}，禁止输出解释。\n" +
            $"上级路径: {parentText}\n" +
            $"商品信息:\n{productText}\n" +
            $"候选 type:\n{candidateLines}\n";

        var output = await TestModelChatAsync(apiBase, apiKey, model, prompt);
        var pickedId = TryExtractIdFromModelOutput(output);
        if (pickedId is not null)
        {
            var matched = candidates.FirstOrDefault(x => x.Id == pickedId.Value);
            if (matched is not null) return matched;
        }

        return candidates[0];
    }

    private static long? TryExtractIdFromModelOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var cleaned = StripMarkdownCodeFence(output);
        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("id", out var idElem))
                {
                    if (idElem.ValueKind == JsonValueKind.Number && idElem.TryGetInt64(out var idNumber)) return idNumber;
                    if (idElem.ValueKind == JsonValueKind.String && long.TryParse(idElem.GetString(), out var idString)) return idString;
                }
            }
        }
        catch
        {
            // ignore parse failure
        }

        var match = Regex.Match(cleaned, @"\d{3,}");
        if (match.Success && long.TryParse(match.Value, out var fallback))
        {
            return fallback;
        }

        return null;
    }

    private static JsonNode ParseJsonOrRawNode(string raw)
    {
        try
        {
            return JsonNode.Parse(raw) ?? new JsonObject { ["raw"] = raw };
        }
        catch
        {
            return new JsonObject { ["raw"] = raw };
        }
    }

    private static int GetEnvInt(string key, int fallback)
    {
        try
        {
            var raw = Environment.GetEnvironmentVariable(key);
            if (int.TryParse(raw, out var value)) return value;
            return fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private sealed class CategoryNodeDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? NameZh { get; set; }
        public List<CategoryNodeDto> CategoryChildren { get; set; } = new();
        public List<TypeNodeDto> TypeChildren { get; set; } = new();
    }

    private sealed class TypeNodeDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? NameZh { get; set; }
    }

    private sealed record ModelProviderCfg(string Id, string Name, string ApiBase, string ApiKey);
    private sealed record CategoryAttributeDef(long Id, string Name, bool IsDictionary, bool IsRequired, bool IsCollection);
    private sealed record DictionaryValueDef(long Id, string Value, string Zh);
    private sealed record CategoryTypePair(long CategoryId, long? TypeId, string Path);
    private sealed record AttrValuePrewarmJob(long CategoryId, long? TypeId, long AttributeId, string Path);
    private sealed record CatalogInitState(
        bool Running,
        bool ForceRefresh,
        bool UpdateOnly,
        bool FullCompare,
        int Total,
        int Completed,
        int Failed,
        int AddedCategories,
        int AddedAttributes,
        string Current,
        string Message,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt)
    {
        public static CatalogInitState Idle() => new(
            Running: false,
            ForceRefresh: false,
            UpdateOnly: false,
            FullCompare: false,
            Total: 0,
            Completed: 0,
            Failed: 0,
            AddedCategories: 0,
            AddedAttributes: 0,
            Current: string.Empty,
            Message: "未开始",
            StartedAt: null,
            CompletedAt: null);

        public static CatalogInitState Starting(bool forceRefresh, bool updateOnly, bool fullCompare) => new(
            Running: true,
            ForceRefresh: forceRefresh,
            UpdateOnly: updateOnly,
            FullCompare: fullCompare,
            Total: 0,
            Completed: 0,
            Failed: 0,
            AddedCategories: 0,
            AddedAttributes: 0,
            Current: string.Empty,
            Message: "准备开始",
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null);

        public object ToDto() => new
        {
            running = Running,
            forceRefresh = ForceRefresh,
            updateOnly = UpdateOnly,
            fullCompare = FullCompare,
            total = Total,
            completed = Completed,
            failed = Failed,
            addedCategories = AddedCategories,
            addedAttributes = AddedAttributes,
            current = Current,
            message = Message,
            startedAt = StartedAt?.ToString("O"),
            completedAt = CompletedAt?.ToString("O")
        };
    }

    private sealed record AttrValuePrewarmState(
        bool Running,
        bool ForceRefresh,
        bool FullCompare,
        int Total,
        int Completed,
        int Failed,
        int Skipped,
        string Current,
        string Message,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt)
    {
        public static AttrValuePrewarmState Idle() => new(
            Running: false,
            ForceRefresh: false,
            FullCompare: false,
            Total: 0,
            Completed: 0,
            Failed: 0,
            Skipped: 0,
            Current: string.Empty,
            Message: "未开始",
            StartedAt: null,
            CompletedAt: null);

        public static AttrValuePrewarmState Starting(bool forceRefresh, bool fullCompare) => new(
            Running: true,
            ForceRefresh: forceRefresh,
            FullCompare: fullCompare,
            Total: 0,
            Completed: 0,
            Failed: 0,
            Skipped: 0,
            Current: string.Empty,
            Message: "准备开始",
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null);

        public object ToDto() => new
        {
            running = Running,
            forceRefresh = ForceRefresh,
            fullCompare = FullCompare,
            total = Total,
            completed = Completed,
            failed = Failed,
            skipped = Skipped,
            current = Current,
            message = Message,
            startedAt = StartedAt?.ToString("O"),
            completedAt = CompletedAt?.ToString("O")
        };
    }

    private sealed record CatalogWarehouseSyncState(
        bool Running,
        int Total,
        int Completed,
        int Failed,
        string Current,
        string Message,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt)
    {
        public static CatalogWarehouseSyncState Idle() => new(
            Running: false,
            Total: 0,
            Completed: 0,
            Failed: 0,
            Current: string.Empty,
            Message: "未开始",
            StartedAt: null,
            CompletedAt: null);

        public static CatalogWarehouseSyncState Starting() => new(
            Running: true,
            Total: 0,
            Completed: 0,
            Failed: 0,
            Current: string.Empty,
            Message: "准备开始",
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null);

        public object ToDto() => new
        {
            running = Running,
            total = Total,
            completed = Completed,
            failed = Failed,
            current = Current,
            message = Message,
            startedAt = StartedAt?.ToString("O"),
            completedAt = CompletedAt?.ToString("O")
        };
    }

    public sealed record LocalZhBackfillResult(
        int CategoryAndAttributeUpdated,
        int CategoryTreeUpdated,
        int CategoryAttrUpdated,
        int OptionValueUpdated,
        int TranslatedUnique);

    private sealed record LocalZhBackfillState(
        bool Running,
        int CategoryAndAttributeUpdated,
        int CategoryTreeUpdated,
        int CategoryAttrUpdated,
        int OptionValueUpdated,
        int TranslatedUnique,
        string Message,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt)
    {
        public static LocalZhBackfillState Idle() => new(
            Running: false,
            CategoryAndAttributeUpdated: 0,
            CategoryTreeUpdated: 0,
            CategoryAttrUpdated: 0,
            OptionValueUpdated: 0,
            TranslatedUnique: 0,
            Message: "未开始",
            StartedAt: null,
            CompletedAt: null);

        public static LocalZhBackfillState Starting() => new(
            Running: true,
            CategoryAndAttributeUpdated: 0,
            CategoryTreeUpdated: 0,
            CategoryAttrUpdated: 0,
            OptionValueUpdated: 0,
            TranslatedUnique: 0,
            Message: "准备开始...",
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null);

        public object ToDto() => new
        {
            running = Running,
            categoryAndAttributeUpdated = CategoryAndAttributeUpdated,
            categoryTreeUpdated = CategoryTreeUpdated,
            categoryAttrUpdated = CategoryAttrUpdated,
            optionValueUpdated = OptionValueUpdated,
            translatedUnique = TranslatedUnique,
            message = Message,
            startedAt = StartedAt?.ToString("O"),
            completedAt = CompletedAt?.ToString("O")
        };
    }

    private sealed class ProductListRequest
    {
        public ProductListFilter? Filter { get; set; }
        public string? LastId { get; set; }
        public int Limit { get; set; } = 50;
    }

    private sealed class ProductListFilter
    {
        public List<string>? OfferId { get; set; }
        public List<string>? ProductId { get; set; }
        public string? Visibility { get; set; }
    }

    private sealed class ProductListResponse
    {
        public ProductListResult? Result { get; set; }
    }

    private sealed class ProductListResult
    {
        public List<ProductListItemDto>? Items { get; set; }
        public string? LastId { get; set; }
        public int? Total { get; set; }
    }

    private sealed class ProductListItemDto
    {
        public string? OfferId { get; set; }
        public long? ProductId { get; set; }
        public string? Name { get; set; }
    }

    private sealed class PostingFbsListRequest
    {
        public PostingFbsListFilter? Filter { get; set; }
        public int Limit { get; set; } = 50;
        public int Offset { get; set; }
        public PostingFbsListWith? With { get; set; }
    }

    private sealed class PostingFbsListFilter
    {
        public string? Since { get; set; }
        public string? To { get; set; }
        public List<string>? Status { get; set; }
    }

    private sealed class PostingFbsListWith
    {
        public bool AnalyticsData { get; set; }
        public bool FinancialData { get; set; }
    }
}
