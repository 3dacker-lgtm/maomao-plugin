using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MaomaoApp.Core.Storage;

namespace MaomaoApp.Api;

public sealed class CatalogResolverService
{
    private static readonly Regex SearchTokenRegex = new(@"[\p{L}\p{Nd}_-]+", RegexOptions.Compiled);
    private static readonly Dictionary<long, string> AttributeZhFallbackById = new()
    {
        [85] = "品牌",
        [4180] = "名称",
        [4191] = "摘要",
        [4298] = "俄罗斯尺码",
        [4382] = "尺寸（毫米）",
        [4383] = "商品重量（克）",
        [4384] = "配置",
        [4385] = "保修期限",
        [4386] = "包装",
        [4389] = "生产国",
        [4967] = "材质",
        [5289] = "镶嵌物",
        [5292] = "镶嵌类型",
        [5308] = "锁具类型",
        [5309] = "材质",
        [8229] = "类型",
        [8789] = "PDF文件名",
        [8790] = "PDF文档",
        [9024] = "卖家代码",
        [9048] = "型号名称",
        [9070] = "18+标识",
        [9163] = "性别",
        [9390] = "目标受众",
        [9661] = "单包装数量",
        [9725] = "系列",
        [9912] = "设计",
        [9917] = "主题",
        [9998] = "闭合方式",
        [10016] = "装饰风格",
        [10017] = "耳环款式",
        [10096] = "商品颜色",
        [10097] = "颜色名称",
        [11254] = "富内容 JSON",
        [11364] = "涂层",
        [11650] = "原厂包装数量",
        [21837] = "Ozon视频：标题",
        [21841] = "Ozon视频：链接",
        [21845] = "Ozon视频封面：链接",
        [22232] = "欧亚经济联盟海关编码",
        [22273] = "Ozon视频：视频中商品",
        [22390] = "合并至相似商品",
        [23171] = "话题标签",
        [23249] = "统一计量单位商品数量",
        [23323] = "配件种类",
        [9160] = "鞋垫长度（厘米）"
    };

    private readonly AppApiService _appApiService;
    private readonly LocalCacheRepository _localCacheRepository;

    public CatalogResolverService(AppApiService appApiService, LocalCacheRepository localCacheRepository)
    {
        _appApiService = appApiService;
        _localCacheRepository = localCacheRepository;
    }

    public async Task<object> RecommendForDraftAsync(CatalogResolverRecommendRequest request)
    {
        var leafTypes = await EnsureLeafTypesReadyAsync();
        var query = BuildRecommendQuery(request);
        var feedback = _localCacheRepository.ListDraftTypeFeedback();
        var scored = leafTypes
            .Select(row => ScoreLeafType(row, query, feedback))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Path, StringComparer.Ordinal)
            .ToList();

        var topLocal = scored
            .Where(x => x.Score > 0)
            .Take(Math.Clamp(request.CandidateLimit ?? 24, 8, 40))
            .ToList();

        CatalogResolverCandidate? best = null;
        var source = "local";

        if (topLocal.Count > 0)
        {
            best = topLocal[0] with { Source = source };
            if (ShouldAiRerank(topLocal))
            {
                var reranked = await TryAiRerankAsync(topLocal, query, request);
                if (reranked is not null)
                {
                    best = reranked with { Source = "local+ai" };
                    source = "local+ai";
                }
            }
        }

        if (best is null || best.Score < 12)
        {
            var fallback = await TryLegacyRecommendFallbackAsync(request);
            if (fallback is not null)
            {
                best = fallback with { Source = "legacy-ai" };
                source = "legacy-ai";
            }
        }

        if (best is null)
        {
            throw new InvalidOperationException("category_recommend_failed");
        }

        var schema = await LoadEditorSchemaCoreAsync(best.CategoryId, best.TypeId, forceRefresh: false, includeValues: true);
        return new
        {
            descriptionCategoryId = best.CategoryId,
            typeId = best.TypeId,
            categoryPathRu = best.Path,
            categoryPathZh = best.PathZh,
            typeName = best.Name,
            typeNameZh = best.NameZh,
            confidence = Math.Round(best.Score, 4),
            source,
            items = schema.Items,
            schemaSource = schema.Source,
            candidates = topLocal.Take(10).Select(x => new
            {
                descriptionCategoryId = x.CategoryId,
                typeId = x.TypeId,
                categoryPathRu = x.Path,
                categoryPathZh = x.PathZh,
                typeName = x.Name,
                typeNameZh = x.NameZh,
                score = Math.Round(x.Score, 4),
                source = x.Source
            }).ToList()
        };
    }

    public async Task<object> LoadEditorSchemaAsync(CatalogResolverSchemaRequest request)
    {
        if (request.CategoryId <= 0 || !request.TypeId.HasValue || request.TypeId.Value <= 0)
        {
            return new
            {
                categoryId = request.CategoryId,
                typeId = request.TypeId,
                items = new List<object>(),
                source = "empty"
            };
        }

        var pair = ResolveCategoryTypePair(request.CategoryId, request.TypeId.Value);
        var effectiveCategoryId = pair.CategoryId;
        var effectiveTypeId = pair.TypeId.GetValueOrDefault(request.TypeId.Value);
        var schema = await LoadEditorSchemaCoreAsync(
            effectiveCategoryId,
            effectiveTypeId,
            request.ForceRefresh == true,
            request.IncludeValues != false);
        return new
        {
            categoryId = effectiveCategoryId,
            typeId = effectiveTypeId,
            items = schema.Items,
            source = schema.Source,
            corrected = effectiveCategoryId != request.CategoryId || effectiveTypeId != request.TypeId.Value
        };
    }

    public async Task<object> LoadAttributeOptionsAsync(CatalogResolverOptionsRequest request)
    {
        if (request.AttributeId <= 0)
        {
            return new { values = new List<object>(), source = "empty" };
        }

        var typeId = request.TypeId.GetValueOrDefault();
        var pair = ResolveCategoryTypePair(request.CategoryId, typeId > 0 ? typeId : (long?)null);
        var effectiveCategoryId = pair.CategoryId;
        var effectiveTypeId = pair.TypeId.GetValueOrDefault();
        typeId = effectiveTypeId;
        long? typeIdObj = typeId > 0 ? typeId : null;
        var localValues = typeId > 0
            ? _localCacheRepository.GetTypeAttributeValues(typeId, request.AttributeId)
            : new List<object>();
        if (request.ForceRefresh != true && localValues.Count > 0)
        {
            return new
            {
                categoryId = effectiveCategoryId,
                typeId = typeIdObj,
                values = localValues,
                source = "local",
                corrected = effectiveCategoryId != request.CategoryId || (request.TypeId.HasValue && request.TypeId.Value != typeId)
            };
        }

        if (effectiveCategoryId <= 0)
        {
            return new
            {
                categoryId = effectiveCategoryId,
                typeId = typeIdObj,
                values = localValues,
                source = localValues.Count > 0 ? "local" : "empty",
                corrected = effectiveCategoryId != request.CategoryId || (request.TypeId.HasValue && request.TypeId.Value != typeId)
            };
        }

        var remoteValues = await _appApiService.ResolveAttributeValuesAsync(
            effectiveCategoryId,
            typeId > 0 ? typeId : null,
            request.AttributeId,
            request.ForceRefresh == true);

        var refreshedLocal = typeId > 0
            ? _localCacheRepository.GetTypeAttributeValues(typeId, request.AttributeId)
            : new List<object>();
        if (refreshedLocal.Count > 0)
        {
            return new
            {
                categoryId = effectiveCategoryId,
                typeId = typeIdObj,
                values = refreshedLocal,
                source = localValues.Count > 0 ? "local+refresh" : "remote+cache",
                corrected = effectiveCategoryId != request.CategoryId || (request.TypeId.HasValue && request.TypeId.Value != typeId)
            };
        }

        var values = remoteValues
            .Select(x => (object)new { id = x.Id, value = x.Value, zh = x.Zh })
            .ToList();
        return new
        {
            categoryId = effectiveCategoryId,
            typeId = typeIdObj,
            values,
            source = values.Count > 0 ? "remote" : "empty",
            corrected = effectiveCategoryId != request.CategoryId || (request.TypeId.HasValue && request.TypeId.Value != typeId)
        };
    }

    private (long CategoryId, long? TypeId) ResolveCategoryTypePair(long categoryId, long? typeId)
    {
        if (typeId.HasValue && typeId.Value > 0)
        {
            var leaf = _localCacheRepository.GetLeafTypeCatalogEntry(typeId.Value);
            if (leaf.HasValue)
            {
                return (leaf.Value.CategoryId, leaf.Value.TypeId);
            }
        }

        return (categoryId, typeId);
    }

    private async Task<(List<Dictionary<string, object?>> Items, string Source)> LoadEditorSchemaCoreAsync(long categoryId, long typeId, bool forceRefresh, bool includeValues)
    {
        var localItems = !forceRefresh
            ? _localCacheRepository.GetTypeAttributesWithValues(typeId)
            : new List<Dictionary<string, object?>>();
        var source = localItems.Count > 0 ? "local" : "empty";
        var needsSourceRepair = localItems.Any(static item => IsLikelyCorruptedAttributeSourceName(Convert.ToString(item.TryGetValue("name", out var nameObj) ? nameObj : null)));

        if (forceRefresh || localItems.Count == 0 || needsSourceRepair)
        {
            try
            {
                var defs = await _appApiService.ResolveCategoryAttributeDefinitionsAsync(categoryId, typeId);
                if (defs.Count > 0)
                {
                    _localCacheRepository.UpsertAttributesAndRelations(
                        typeId,
                        defs.Select(x => (x.Id, x.Name, (string?)null, x.IsRequired, x.IsCollection, x.IsDictionary)).ToList());
                    localItems = _localCacheRepository.GetTypeAttributesWithValues(typeId);
                    source = forceRefresh
                        ? "remote+cache"
                        : needsSourceRepair
                            ? "local+repair"
                            : "cache-miss+remote";
                }
            }
            catch when (!forceRefresh && localItems.Count > 0)
            {
                source = needsSourceRepair ? "local" : source;
            }
        }

        if (!includeValues)
        {
            localItems = localItems
                .Select(CloneAttributeItemWithoutValues)
                .ToList();
        }

        // Priority 1: persistent attribute-id zh map.
        var attrIds = localItems
            .Select(x => TryToLong(x.TryGetValue("id", out var idObj) ? idObj : null))
            .Where(x => x > 0)
            .Distinct()
            .ToList();
        var zhMapById = attrIds.Count > 0
            ? _localCacheRepository.GetAttributeZhMapByIds(attrIds)
            : new Dictionary<long, string>();

        foreach (var item in localItems)
        {
            var attrId = TryToLong(item.TryGetValue("id", out var idObj) ? idObj : null);
            if (attrId <= 0) continue;
            if (!zhMapById.TryGetValue(attrId, out var zhById) || string.IsNullOrWhiteSpace(zhById)) continue;
            if (!ContainsChineseText(zhById)) continue;
            var currentZh = item.TryGetValue("nameZh", out var zhObj) ? Convert.ToString(zhObj)?.Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(currentZh) || !ContainsChineseText(currentZh))
            {
                item["nameZh"] = zhById.Trim();
            }
        }

        // Priority 2: Local text translation map by russian source text.
        var namesNeedingTranslation = localItems
            .Where(x => string.IsNullOrWhiteSpace(Convert.ToString(x.TryGetValue("nameZh", out var zhObj) ? zhObj : null)?.Trim()))
            .Select(x => Convert.ToString(x.TryGetValue("name", out var nameObj) ? nameObj : null)?.Trim() ?? string.Empty)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var nameZhMap = namesNeedingTranslation.Count > 0
            ? _localCacheRepository.GetTranslationsBySources(namesNeedingTranslation)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in localItems)
        {
            var currentZh = item.TryGetValue("nameZh", out var zhObj) ? Convert.ToString(zhObj)?.Trim() : string.Empty;
            if (!string.IsNullOrWhiteSpace(currentZh) && ContainsChineseText(currentZh)) continue;
            var name = Convert.ToString(item.TryGetValue("name", out var nameObj) ? nameObj : null)?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!nameZhMap.TryGetValue(name, out var zhByName) || string.IsNullOrWhiteSpace(zhByName)) continue;
            if (!ContainsChineseText(zhByName)) continue;
            item["nameZh"] = zhByName.Trim();
        }

        // Priority 3: deterministic built-in fallback.
        foreach (var item in localItems)
        {
            var attrId = 0L;
            if (item.TryGetValue("id", out var idObj))
            {
                attrId = TryToLong(idObj);
            }
            if (attrId <= 0) continue;
            if (!AttributeZhFallbackById.TryGetValue(attrId, out var zh) || string.IsNullOrWhiteSpace(zh)) continue;

            var currentZh = item.TryGetValue("nameZh", out var zhObj) ? Convert.ToString(zhObj)?.Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(currentZh) || !ContainsChineseText(currentZh))
            {
                item["nameZh"] = zh.Trim();
            }
        }

        return (localItems, source);
    }

    private static long TryToLong(object? value)
    {
        if (value is null) return 0;
        if (value is long l) return l;
        if (value is int i) return i;
        if (value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Number && je.TryGetInt64(out var num)) return num;
            if (je.ValueKind == JsonValueKind.String && long.TryParse(je.GetString(), out var parsed)) return parsed;
            return 0;
        }
        return long.TryParse(Convert.ToString(value), out var parsed2) ? parsed2 : 0;
    }

    private static bool ContainsChineseText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF);
    }

    private static bool IsLikelyCorruptedAttributeSourceName(string? text)
    {
        var value = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        if (string.IsNullOrWhiteSpace(value)) return true;

        // Ozon 原始属性名应以俄文/拉丁文为主，若缓存成中文，通常说明旧缓存被错误翻译污染。
        return ContainsChineseText(value);
    }

    private async Task<List<(long TypeId, long CategoryId, string Name, string? NameZh, string Path)>> EnsureLeafTypesReadyAsync()
    {
        var leafTypes = _localCacheRepository.ListLeafTypeCatalog();
        if (leafTypes.Count > 0)
        {
            return leafTypes;
        }

        await _appApiService.LoadCategoryTreeAsync(false);
        return _localCacheRepository.ListLeafTypeCatalog();
    }

    private static Dictionary<string, object?> CloneAttributeItemWithoutValues(Dictionary<string, object?> item)
    {
        return new Dictionary<string, object?>(item)
        {
            ["values"] = new List<object>()
        };
    }

    private static CatalogRecommendQuery BuildRecommendQuery(CatalogResolverRecommendRequest request)
    {
        var texts = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.Title)) texts.Add(request.Title.Trim());
        if (!string.IsNullOrWhiteSpace(request.Description)) texts.Add(request.Description.Trim());
        if (request.Tags is not null)
        {
            texts.AddRange(request.Tags.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
        }
        if (request.CategoryPath is not null)
        {
            texts.AddRange(request.CategoryPath.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
        }
        if (request.Attributes.HasValue)
        {
            texts.AddRange(ExtractTextsFromJson(request.Attributes.Value));
        }
        if (request.Collected.HasValue)
        {
            texts.AddRange(ExtractTextsFromJson(request.Collected.Value));
        }

        var corpus = string.Join("\n", texts.Where(x => !string.IsNullOrWhiteSpace(x)));
        var titleTokens = ExtractTokens(request.Title ?? string.Empty);
        var pathTokens = ExtractTokens(string.Join(" ", request.CategoryPath ?? new List<string>()));
        var allTokens = ExtractTokens(corpus);
        return new CatalogRecommendQuery(
            request.Title?.Trim() ?? string.Empty,
            request.Description?.Trim() ?? string.Empty,
            corpus,
            allTokens,
            titleTokens,
            pathTokens);
    }

    private CatalogResolverCandidate ScoreLeafType(
        (long TypeId, long CategoryId, string Name, string? NameZh, string Path) row,
        CatalogRecommendQuery query,
        IReadOnlyList<(long TypeId, long CategoryId, string Title, string Description, string Tags, string CategoryPath)> feedbackRows)
    {
        var text = string.Join("\n", new[] { row.Path, row.Name, row.NameZh ?? string.Empty }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var candidateTokens = ExtractTokens(text);
        var candidateTokenSet = candidateTokens.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var score = 0d;

        score += ScoreTokenSet(query.TitleTokens, candidateTokenSet, 4.8);
        score += ScoreTokenSet(query.PathTokens, candidateTokenSet, 7.5);
        score += ScoreTokenSet(query.AllTokens, candidateTokenSet, 1.25);

        if (!string.IsNullOrWhiteSpace(query.Title))
        {
            var title = query.Title.ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(row.NameZh) && row.NameZh!.ToLowerInvariant().Contains(title, StringComparison.Ordinal))
            {
                score += 18;
            }
            if (row.Name.ToLowerInvariant().Contains(title, StringComparison.Ordinal))
            {
                score += 14;
            }
        }

        if (!string.IsNullOrWhiteSpace(row.NameZh) && query.PathTokens.Any())
        {
            var zhLower = row.NameZh!.ToLowerInvariant();
            score += query.PathTokens.Count(token => zhLower.Contains(token, StringComparison.Ordinal)) * 4.5;
        }

        var feedbackBoost = ScoreFeedback(row.TypeId, query, feedbackRows);
        score += feedbackBoost;

        return new CatalogResolverCandidate(
            row.TypeId,
            row.CategoryId,
            row.Name,
            row.NameZh,
            row.Path,
            string.Empty,
            score,
            "local");
    }

    private static double ScoreTokenSet(IReadOnlyList<string> queryTokens, HashSet<string> candidateTokens, double weight)
    {
        if (queryTokens.Count == 0 || candidateTokens.Count == 0) return 0;
        var matched = 0;
        foreach (var token in queryTokens)
        {
            if (candidateTokens.Contains(token))
            {
                matched++;
            }
        }
        return matched * weight;
    }

    private static double ScoreFeedback(
        long typeId,
        CatalogRecommendQuery query,
        IReadOnlyList<(long TypeId, long CategoryId, string Title, string Description, string Tags, string CategoryPath)> feedbackRows)
    {
        var relevant = feedbackRows.Where(x => x.TypeId == typeId).Take(8).ToList();
        if (relevant.Count == 0 || query.AllTokens.Count == 0)
        {
            return 0;
        }

        var best = 0d;
        foreach (var row in relevant)
        {
            var feedbackTokens = ExtractTokens(string.Join("\n", new[] { row.Title, row.Description, row.Tags, row.CategoryPath }));
            if (feedbackTokens.Count == 0) continue;
            var overlap = feedbackTokens.Intersect(query.AllTokens, StringComparer.OrdinalIgnoreCase).Count();
            if (overlap == 0) continue;
            var ratio = overlap / (double)Math.Max(1, Math.Min(feedbackTokens.Count, query.AllTokens.Count));
            if (ratio > best)
            {
                best = ratio;
            }
        }

        return best * 18;
    }

    private static bool ShouldAiRerank(IReadOnlyList<CatalogResolverCandidate> candidates)
    {
        if (candidates.Count < 2) return false;
        var best = candidates[0].Score;
        var second = candidates[1].Score;
        if (best <= 0) return false;
        return best < 32 || (best - second) < 8;
    }

    private async Task<CatalogResolverCandidate?> TryAiRerankAsync(
        IReadOnlyList<CatalogResolverCandidate> candidates,
        CatalogRecommendQuery query,
        CatalogResolverRecommendRequest request)
    {
        try
        {
            var candidateLines = candidates
                .Take(18)
                .Select((x, index) => $"{index + 1}. type_id={x.TypeId}; category_id={x.CategoryId}; path={x.Path}; type={x.Name}; zh={x.NameZh ?? string.Empty}")
                .ToList();
            var prompt =
                "Choose the best Ozon type for the product. Return JSON only: {\"type_id\":123}.\n" +
                $"Title: {query.Title}\n" +
                $"Description: {query.Description}\n" +
                $"Category path: {string.Join(" / ", request.CategoryPath ?? new List<string>())}\n" +
                $"Tags: {string.Join(", ", request.Tags ?? new List<string>())}\n" +
                "Candidates:\n" +
                string.Join("\n", candidateLines);
            var raw = await _appApiService.TestModelChatAsync(request.ApiBase, request.ApiKey, request.Model, prompt);
            var typeId = TryExtractTypeId(raw);
            if (!typeId.HasValue) return null;
            return candidates.FirstOrDefault(x => x.TypeId == typeId.Value);
        }
        catch
        {
            return null;
        }
    }

    private async Task<CatalogResolverCandidate?> TryLegacyRecommendFallbackAsync(CatalogResolverRecommendRequest request)
    {
        try
        {
            var raw = await _appApiService.RecommendCategoryLeafAsync(
                request.Title,
                request.Description,
                request.Tags,
                request.ApiBase,
                request.ApiKey,
                request.Model);
            var node = JsonNode.Parse(JsonSerializer.Serialize(raw)) as JsonObject;
            if (node is null) return null;
            var categoryId = ReadLong(node, "descriptionCategoryId", "description_category_id");
            var typeId = ReadLong(node, "typeId", "type_id");
            if (!categoryId.HasValue || categoryId.Value <= 0 || !typeId.HasValue || typeId.Value <= 0)
            {
                return null;
            }

            var local = _localCacheRepository.GetLeafTypeCatalogEntry(typeId.Value);
            if (local.HasValue)
            {
                return new CatalogResolverCandidate(
                    local.Value.TypeId,
                    local.Value.CategoryId,
                    local.Value.Name,
                    local.Value.NameZh,
                    local.Value.Path,
                    string.Empty,
                    0,
                    "legacy-ai");
            }

            return new CatalogResolverCandidate(
                typeId.Value,
                categoryId.Value,
                ReadString(node, "typeName", "type_name") ?? string.Empty,
                string.Empty,
                ReadString(node, "categoryPathRu", "category_path_ru") ?? string.Empty,
                string.Empty,
                0,
                "legacy-ai");
        }
        catch
        {
            return null;
        }
    }

    private static long? TryExtractTypeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var node = JsonNode.Parse(raw);
            if (node is JsonObject obj)
            {
                var parsed = ReadLong(obj, "type_id", "typeId", "id");
                if (parsed.HasValue && parsed.Value > 0)
                {
                    return parsed.Value;
                }
            }
        }
        catch
        {
            // ignore
        }

        var match = Regex.Match(raw, @"(?<!\d)(\d{3,})(?!\d)");
        if (match.Success && long.TryParse(match.Value, out var typeId))
        {
            return typeId;
        }
        return null;
    }

    private static List<string> ExtractTextsFromJson(JsonElement element)
    {
        var texts = new List<string>();
        ExtractTextsFromJsonCore(element, texts);
        return texts;
    }

    private static void ExtractTextsFromJsonCore(JsonElement element, List<string> sink)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sink.Add(text);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    ExtractTextsFromJsonCore(item, sink);
                }
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    ExtractTextsFromJsonCore(property.Value, sink);
                }
                break;
        }
    }

    private static List<string> ExtractTokens(string text)
    {
        return SearchTokenRegex.Matches((text ?? string.Empty).ToLowerInvariant())
            .Select(x => x.Value.Trim('_', '-'))
            .Where(x => x.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();
    }

    private static long? ReadLong(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj[key] is not JsonValue value) continue;
            if (value.TryGetValue<long>(out var longValue)) return longValue;
            if (value.TryGetValue<int>(out var intValue)) return intValue;
            if (value.TryGetValue<string>(out var text) && long.TryParse(text, out var parsed)) return parsed;
        }
        return null;
    }

    private static string? ReadString(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            {
                return text.Trim();
            }
        }
        return null;
    }

    private sealed record CatalogRecommendQuery(
        string Title,
        string Description,
        string Corpus,
        List<string> AllTokens,
        List<string> TitleTokens,
        List<string> PathTokens);

    private sealed record CatalogResolverCandidate(
        long TypeId,
        long CategoryId,
        string Name,
        string? NameZh,
        string Path,
        string PathZh,
        double Score,
        string Source);
}

public sealed record CatalogResolverRecommendRequest(
    string? DraftId,
    string? Title,
    string? Description,
    List<string>? Tags,
    List<string>? CategoryPath,
    JsonElement? Attributes,
    JsonElement? Collected,
    string? ApiBase,
    string? ApiKey,
    string? Model,
    int? CandidateLimit);

public sealed record CatalogResolverSchemaRequest(long CategoryId, long? TypeId, bool? ForceRefresh, bool? IncludeValues);

public sealed record CatalogResolverOptionsRequest(long CategoryId, long? TypeId, long AttributeId, bool? ForceRefresh);

public sealed record ResolvedCategoryAttributeDef(long Id, string Name, bool IsRequired, bool IsCollection, bool IsDictionary);

public sealed record ResolvedDictionaryValue(long Id, string Value, string Zh);
