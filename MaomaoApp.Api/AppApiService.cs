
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
    private const string OzonBaseUrl = "https://api-seller.ozon.ru";
    private const string DefaultModelApiBase = "https://timesniper.club/v1";
    private const string DefaultModelApiKey = "sk-wn1otkHTMN03IBDte49KmSlRKzj6QLXLrT14sgM4Jdh8kXG5";
    private const string DefaultModelName = "gpt-5.1-codex";
    private const string ModelApiBaseSettingKey = "model.api_base";
    private const string ModelApiKeySettingKey = "model.api_key";
    private const string ModelNameSettingKey = "model.name";
    private const string ModelProvidersSettingKey = "model.providers";
    private const string ModelCurrentProviderIdSettingKey = "model.provider_current";
    private const string OzonBlockedAttributeIdsSettingKey = "ozon.attribute.block_ids";
    private const string OzonAttributeDefaultMapSettingKey = "ozon.attribute.default_map";
    private const int ModelChatMaxOutputTokens = 1600;
    private static readonly string CategoryTreeCachePath = Path.Combine(AppContext.BaseDirectory, "data", "ozon_category_tree_full.json");
    private static readonly string CategoryAttrCatalogCachePath = Path.Combine(AppContext.BaseDirectory, "data", "ozon_category_attr_catalog.json");
    private static readonly ConcurrentDictionary<string, byte> AttributeValuesNotFoundCache = new();

    private readonly DraftRepository _draftRepository;
    private readonly OzonAccountRepository _accountRepository;
    private readonly AppSettingRepository _appSettingRepository;
    private readonly HttpClient _httpClient;
    private readonly object _catalogInitLock = new();
    private CatalogInitState _catalogInitState = CatalogInitState.Idle();
    private Task? _catalogInitTask;

    public AppApiService(
        DraftRepository draftRepository,
        OzonAccountRepository accountRepository,
        AppSettingRepository appSettingRepository,
        IHttpClientFactory httpClientFactory)
    {
        _draftRepository = draftRepository;
        _accountRepository = accountRepository;
        _appSettingRepository = appSettingRepository;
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
        var providersRaw = _appSettingRepository.Get(ModelProvidersSettingKey);
        var providers = ParseModelProviders(providersRaw);
        if (providers.Count == 0)
        {
            providers.Add(new ModelProviderCfg(
                Id: "default",
                Name: "默认来源",
                ApiBase: string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase!.Trim(),
                ApiKey: string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey!.Trim()));
        }
        var currentProviderId = (_appSettingRepository.Get(ModelCurrentProviderIdSettingKey) ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(currentProviderId) || providers.All(x => !string.Equals(x.Id, currentProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            currentProviderId = providers[0].Id;
        }
        var current = providers.First(x => string.Equals(x.Id, currentProviderId, StringComparison.OrdinalIgnoreCase));
        var selected = string.IsNullOrWhiteSpace(model) ? DefaultModelName : model!.Trim();
        return new
        {
            apiBase = current.ApiBase,
            apiKey = current.ApiKey,
            model = selected,
            currentProviderId,
            providers = providers.Select(x => new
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
        IEnumerable<ModelProviderRequest>? providers = null,
        string? currentProviderId = null)
    {
        var selected = string.IsNullOrWhiteSpace(model) ? DefaultModelName : model.Trim();
        var normalizedProviders = NormalizeModelProviders(
            providers,
            fallbackApiBase: apiBase,
            fallbackApiKey: apiKey);
        if (normalizedProviders.Count == 0)
        {
            normalizedProviders.Add(new ModelProviderCfg(
                Id: "default",
                Name: "默认来源",
                ApiBase: string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase!.Trim(),
                ApiKey: string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey!.Trim()));
        }

        var selectedProviderId = string.IsNullOrWhiteSpace(currentProviderId)
            ? normalizedProviders[0].Id
            : currentProviderId.Trim();
        if (normalizedProviders.All(x => !string.Equals(x.Id, selectedProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            selectedProviderId = normalizedProviders[0].Id;
        }
        var current = normalizedProviders.First(x => string.Equals(x.Id, selectedProviderId, StringComparison.OrdinalIgnoreCase));

        _appSettingRepository.Set(ModelApiBaseSettingKey, current.ApiBase);
        _appSettingRepository.Set(ModelApiKeySettingKey, current.ApiKey);
        _appSettingRepository.Set(ModelNameSettingKey, selected);
        _appSettingRepository.Set(ModelCurrentProviderIdSettingKey, selectedProviderId);
        _appSettingRepository.Set(ModelProvidersSettingKey, JsonSerializer.Serialize(normalizedProviders));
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
        var map = ParseDefaultValueMap(mapText);
        return new
        {
            blockedIds = Array.Empty<long>(),
            blockedIdsText = string.Empty,
            defaultMapText = mapText,
            defaultMap = map.Select(x => new { id = x.Key, value = x.Value }).ToList()
        };
    }

    public object SaveBlockedAttributeSettings(string? blockedIdsText, string? defaultValueIdsText, string? defaultMapText)
    {
        var text = defaultMapText?.Trim() ?? string.Empty;
        _appSettingRepository.Set(OzonBlockedAttributeIdsSettingKey, string.Empty);
        _appSettingRepository.Set(OzonAttributeDefaultMapSettingKey, text);
        var map = ParseDefaultValueMap(text);
        return new
        {
            blockedIds = Array.Empty<long>(),
            blockedIdsText = string.Empty,
            defaultMapText = text,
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
            throw new InvalidOperationException($"加载模型失败: {error}");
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
            throw new InvalidOperationException($"??????: {error}");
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

        throw new InvalidOperationException("????????responses ???????????????????");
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

        using var response = await _httpClient.SendAsync(message);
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

        using var response = await _httpClient.SendAsync(message);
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
        if (!forceRefresh)
        {
            var cached = TryLoadCategoryTreeFromDisk();
            if (cached is not null)
            {
                return cached;
            }
        }

        try
        {
            return await FetchAndCacheCategoryTreeAsync();
        }
        catch
        {
            var cached = TryLoadCategoryTreeFromDisk();
            if (cached is not null)
            {
                return cached;
            }

            throw;
        }
    }

    public async Task WarmupCategoryTreeCacheAsync()
    {
        try
        {
            await FetchAndCacheCategoryTreeAsync();
        }
        catch
        {
            // keep startup resilient; runtime calls can retry and/or use cached file.
        }
    }

    public object GetCategoryCatalogInitStatus()
    {
        lock (_catalogInitLock)
        {
            return _catalogInitState.ToDto();
        }
    }

    public object StartCategoryCatalogInit(bool forceRefresh, bool updateOnly)
    {
        lock (_catalogInitLock)
        {
            if (_catalogInitState.Running)
            {
                return _catalogInitState.ToDto();
            }

            _catalogInitState = CatalogInitState.Starting(forceRefresh, updateOnly);
            _catalogInitTask = Task.Run(() => BuildCategoryAttrCatalogAsync(forceRefresh, updateOnly));
            return _catalogInitState.ToDto();
        }
    }

    public async Task<object> LoadLocalCategoryAttributesAsync(string categoryId, string? typeId)
    {
        var category = TryParseLong(categoryId);
        if (category <= 0)
        {
            return new { items = Array.Empty<object>(), source = "local", found = false };
        }

        var type = string.IsNullOrWhiteSpace(typeId) ? 0 : TryParseLong(typeId);
        if (!File.Exists(CategoryAttrCatalogCachePath))
        {
            return new { items = Array.Empty<object>(), source = "local", found = false };
        }

        try
        {
            var raw = await File.ReadAllTextAsync(CategoryAttrCatalogCachePath, Encoding.UTF8);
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

        foreach (var chunk in Chunk(names, 25))
        {
            var translated = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, chunk);
            foreach (var (key, value) in translated)
            {
                result[key] = string.IsNullOrWhiteSpace(value) ? key : value.Trim();
            }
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
        using var response = await _httpClient.SendAsync(request);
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
        var defs = await LoadCategoryAttributeDefsAsync(account, TryParseLong(categoryId), string.IsNullOrWhiteSpace(typeId) ? null : TryParseLong(typeId));
        var output = new List<object>();

        foreach (var def in defs.OrderByDescending(x => x.IsRequired).ThenBy(x => x.Name))
        {
            List<object> values = new();
            if (includeValues && (def.IsDictionary || def.IsCollection))
            {
                var dictionaryValues = await LoadAttributeValuesAsync(
                    account,
                    TryParseLong(categoryId),
                    string.IsNullOrWhiteSpace(typeId) ? null : TryParseLong(typeId),
                    def.Id);
                values = dictionaryValues
                    .Take(Math.Max(1, valuesLimit))
                    .Select(v => (object)new { id = v.Id, value = v.Value })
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
        return values.Select(v => (object)new { id = v.Id, value = v.Value }).ToList();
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
        var normalizedCategoryId = ReadJsonLong(ozonItem, "description_category_id");
        var normalizedTypeId = ReadJsonLong(ozonItem, "type_id");
        if (normalizedCategoryId.HasValue && normalizedCategoryId.Value > 0) root["description_category_id"] = normalizedCategoryId.Value;
        else root.Remove("description_category_id");
        if (normalizedTypeId.HasValue && normalizedTypeId.Value > 0) root["type_id"] = normalizedTypeId.Value;
        else root.Remove("type_id");
        await EnsureSummaryAndThemeAttributesAsync(ozonItem, root, account);
        ApplyGlobalAttributeFilter(ozonItem);
        root["ozon_item"] = ozonItem.DeepClone();

        var importBody = new JsonObject
        {
            ["items"] = new JsonArray(ozonItem.DeepClone())
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/import");
        request.Headers.Add("Client-Id", account.SellerId);
        request.Headers.Add("Api-Key", account.ApiKey);
        request.Content = new StringContent(importBody.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request);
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

        using var response = await _httpClient.SendAsync(request);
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

    private static List<JsonObject> BuildResponsesPayloads(string model, string prompt)
    {
        var textFormat = new JsonObject
        {
            ["format"] = new JsonObject
            {
                ["type"] = "text"
            }
        };

        var inputMessage = new JsonArray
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
                ["input"] = inputMessage,
                ["text"] = textFormat,
                ["max_output_tokens"] = ModelChatMaxOutputTokens,
                ["store"] = false
            },
            new JsonObject
            {
                ["model"] = model,
                ["input"] = prompt,
                ["text"] = textFormat,
                ["max_output_tokens"] = ModelChatMaxOutputTokens,
                ["store"] = false
            },
            new JsonObject
            {
                ["model"] = model,
                ["input"] = inputMessage,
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
        }
        catch
        {
            // ignore JSON parse errors
        }

        return null;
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

    private static long TryParseLong(string value)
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
                    ["content"] = "Translate Ozon category labels from Russian to Simplified Chinese. Return JSON object only. Format: {\"translations\":[{\"source\":\"...\",\"zh\":\"...\"}]}"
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

                var source = item.TryGetProperty("source", out var sourceElem) && sourceElem.ValueKind == JsonValueKind.String
                    ? sourceElem.GetString()
                    : null;
                var zh = item.TryGetProperty("zh", out var zhElem) && zhElem.ValueKind == JsonValueKind.String
                    ? zhElem.GetString()
                    : null;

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
            ["price"] = price,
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

    private async Task NormalizeCategoryTypePairAsync(JsonObject item)
    {
        var categoryId = ReadJsonLong(item, "description_category_id");
        var typeId = ReadJsonLong(item, "type_id");
        if (!typeId.HasValue || typeId.Value <= 0) return;

        try
        {
            // Use fresh tree on publish to avoid stale category/type pairs from old cache.
            var tree = await LoadCategoryTreeAsync(true);
            if (tree is null) return;
            var pairs = CollectCategoryTypePairs(ParseCategoryRoots(tree));
            if (pairs.Count == 0) return;

            if (categoryId.HasValue && categoryId.Value > 0)
            {
                var exact = pairs.Any(x => x.CategoryId == categoryId.Value && x.TypeId == typeId.Value);
                if (exact) return;
            }

            var byType = pairs.FirstOrDefault(x => x.TypeId.HasValue && x.TypeId.Value == typeId.Value);
            if (byType is not null)
            {
                item["description_category_id"] = byType.CategoryId;
                item["type_id"] = typeId.Value;
                return;
            }

            // Fallback: resolve directly from raw tree structure to avoid parser-shape mismatches.
            var byTypeRaw = FindParentCategoryIdByTypeIdRaw(tree, typeId.Value);
            if (byTypeRaw.HasValue && byTypeRaw.Value > 0)
            {
                item["description_category_id"] = byTypeRaw.Value;
                item["type_id"] = typeId.Value;
                return;
            }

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
        using var response = await _httpClient.SendAsync(request);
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

    private async Task<List<DictionaryValueDef>> LoadAttributeValuesAsync(OzonAccount account, long categoryId, long? typeId, long attributeId, bool forceRefresh = false)
    {
        var cacheKey = $"{categoryId}:{typeId?.ToString() ?? "0"}:{attributeId}";
        if (forceRefresh)
        {
            AttributeValuesNotFoundCache.TryRemove(cacheKey, out _);
        }
        if (AttributeValuesNotFoundCache.ContainsKey(cacheKey))
        {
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

        using var response = await PostAttributeValuesAsync(account, bodyText);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode == 404)
            {
                AttributeValuesNotFoundCache[cacheKey] = 1;
            }
            return new List<DictionaryValueDef>();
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
            output.Add(new DictionaryValueDef(id, value.Trim()));
        }
        return output;
    }

    private async Task<HttpResponseMessage> PostAttributeValuesAsync(OzonAccount account, string bodyText)
    {
        async Task<HttpResponseMessage> PostToAsync(string path)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}{path}");
            req.Headers.Add("Client-Id", account.SellerId);
            req.Headers.Add("Api-Key", account.ApiKey);
            req.Content = new StringContent(bodyText, Encoding.UTF8, "application/json");
            return await _httpClient.SendAsync(req);
        }

        var primary = await PostToAsync("/v1/description-category/attribute/values");
        if ((int)primary.StatusCode != 404)
        {
            return primary;
        }

        primary.Dispose();
        return await PostToAsync("/v2/category/attribute/values");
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

        using var response = await _httpClient.SendAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(responseText);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(CategoryTreeCachePath)!);
        File.WriteAllText(CategoryTreeCachePath, responseText, Encoding.UTF8);
        return JsonNode.Parse(responseText);
    }

    private async Task BuildCategoryAttrCatalogAsync(bool forceRefresh, bool updateOnly)
    {
        try
        {
            SetCatalogState(s => s with
            {
                Running = true,
                ForceRefresh = forceRefresh,
                UpdateOnly = updateOnly,
                Message = updateOnly ? "???????????..." : "????????????...",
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
            var pairs = CollectCategoryTypePairs(roots);
            SetCatalogState(s => s with
            {
                Total = pairs.Count,
                Message = updateOnly ? $"?????? {pairs.Count} ?????" : $"??????? {pairs.Count} ?????"
            });

            var account = GetCurrentAccount() ?? throw new InvalidOperationException("current_account_required");
            JsonObject catalogRoot = new();
            JsonObject entries = new();
            if (updateOnly && File.Exists(CategoryAttrCatalogCachePath))
            {
                try
                {
                    catalogRoot = JsonNode.Parse(await File.ReadAllTextAsync(CategoryAttrCatalogCachePath, Encoding.UTF8)) as JsonObject ?? new JsonObject();
                    entries = catalogRoot["entries"] as JsonObject ?? new JsonObject();
                }
                catch
                {
                    catalogRoot = new JsonObject();
                    entries = new JsonObject();
                }
            }

            var errors = new JsonArray();
            var processed = 0;
            var failed = 0;
            var addedCategories = 0;
            var addedAttributes = 0;

            foreach (var pair in pairs)
            {
                try
                {
                    SetCatalogState(s => s with
                    {
                        Current = $"{pair.CategoryId}:{pair.TypeId?.ToString() ?? "0"}",
                        Message = $"{(updateOnly ? "??" : "???")} {pair.Path}"
                    });

                    var key = $"{pair.CategoryId}:{pair.TypeId?.ToString() ?? "0"}";
                    var existingEntry = entries[key] as JsonObject;
                    var existingAttrs = existingEntry?["attributes"] as JsonArray;
                    var existingAttrIds = new HashSet<long>();
                    if (existingAttrs is not null)
                    {
                        foreach (var attrNode in existingAttrs)
                        {
                            if (attrNode is not JsonObject attrObj) continue;
                            var attrId = ReadJsonLong(attrObj, "id");
                            if (attrId.HasValue && attrId.Value > 0) existingAttrIds.Add(attrId.Value);
                        }
                    }

                    var defs = await LoadCategoryAttributeDefsAsync(account, pair.CategoryId, pair.TypeId);
                    if (existingEntry is null || !updateOnly)
                    {
                        var attrs = new JsonArray();
                        foreach (var def in defs.OrderByDescending(x => x.IsRequired).ThenBy(x => x.Name))
                        {
                            attrs.Add(await BuildCatalogAttributeItemAsync(account, pair.CategoryId, pair.TypeId, def));
                        }

                        entries[key] = new JsonObject
                        {
                            ["categoryId"] = pair.CategoryId,
                            ["typeId"] = pair.TypeId,
                            ["path"] = pair.Path,
                            ["attributes"] = attrs
                        };
                        if (updateOnly) addedCategories++;
                    }
                    else
                    {
                        var targetAttrs = existingAttrs ?? new JsonArray();
                        existingEntry["attributes"] = targetAttrs;
                        foreach (var def in defs.OrderByDescending(x => x.IsRequired).ThenBy(x => x.Name))
                        {
                            if (existingAttrIds.Contains(def.Id)) continue;
                            targetAttrs.Add(await BuildCatalogAttributeItemAsync(account, pair.CategoryId, pair.TypeId, def));
                            addedAttributes++;
                        }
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
                            ["categoryId"] = pair.CategoryId,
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
            }

            if (!updateOnly)
            {
                catalogRoot = new JsonObject();
            }
            catalogRoot["generatedAt"] = DateTimeOffset.UtcNow.ToString("O");
            catalogRoot["mode"] = updateOnly ? "update" : "init";
            catalogRoot["total"] = pairs.Count;
            catalogRoot["completed"] = processed;
            catalogRoot["failed"] = failed;
            catalogRoot["addedCategories"] = addedCategories;
            catalogRoot["addedAttributes"] = addedAttributes;
            catalogRoot["entries"] = entries;
            catalogRoot["errors"] = errors;

            Directory.CreateDirectory(Path.GetDirectoryName(CategoryAttrCatalogCachePath)!);
            await File.WriteAllTextAsync(CategoryAttrCatalogCachePath, catalogRoot.ToJsonString(), Encoding.UTF8);

            SetCatalogState(s => s with
            {
                Running = false,
                Completed = processed,
                Failed = failed,
                AddedCategories = addedCategories,
                AddedAttributes = addedAttributes,
                Message = updateOnly
                    ? $"????: ???? {addedCategories}????? {addedAttributes}??? {failed}"
                    : $"?????: ?? {processed}??? {failed}",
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

    private async Task<JsonObject> BuildCatalogAttributeItemAsync(OzonAccount account, long categoryId, long? typeId, CategoryAttributeDef def)
    {
        var values = new JsonArray();
        if (def.IsDictionary || def.IsCollection)
        {
            var opts = await LoadAttributeValuesAsync(account, categoryId, typeId, def.Id);
            foreach (var opt in opts)
            {
                values.Add(new JsonObject
                {
                    ["id"] = opt.Id,
                    ["value"] = opt.Value
                });
            }
        }

        return new JsonObject
        {
            ["id"] = def.Id,
            ["name"] = def.Name,
            ["isRequired"] = def.IsRequired,
            ["isCollection"] = def.IsCollection,
            ["isDictionary"] = def.IsDictionary,
            ["values"] = values
        };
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

    private static JsonNode? TryLoadCategoryTreeFromDisk()
    {
        try
        {
            if (!File.Exists(CategoryTreeCachePath))
            {
                return null;
            }

            var content = File.ReadAllText(CategoryTreeCachePath, Encoding.UTF8);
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
            var children = obj["children"] as JsonArray ?? new JsonArray();
            var parsedChildren = ParseCategoryNodes(children);
            var parsedTypes = ParseTypeNodes(children);

            output.Add(new CategoryNodeDto
            {
                Id = categoryId.Value,
                Name = name,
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
                output.Add(new TypeNodeDto { Id = typeId.Value, Name = name });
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
        public List<CategoryNodeDto> CategoryChildren { get; set; } = new();
        public List<TypeNodeDto> TypeChildren { get; set; } = new();
    }

    private sealed class TypeNodeDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed record ModelProviderCfg(string Id, string Name, string ApiBase, string ApiKey);
    private sealed record CategoryAttributeDef(long Id, string Name, bool IsDictionary, bool IsRequired, bool IsCollection);
    private sealed record DictionaryValueDef(long Id, string Value);
    private sealed record CategoryTypePair(long CategoryId, long? TypeId, string Path);
    private sealed record CatalogInitState(
        bool Running,
        bool ForceRefresh,
        bool UpdateOnly,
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
            Total: 0,
            Completed: 0,
            Failed: 0,
            AddedCategories: 0,
            AddedAttributes: 0,
            Current: string.Empty,
            Message: "未开始",
            StartedAt: null,
            CompletedAt: null);

        public static CatalogInitState Starting(bool forceRefresh, bool updateOnly) => new(
            Running: true,
            ForceRefresh: forceRefresh,
            UpdateOnly: updateOnly,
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
