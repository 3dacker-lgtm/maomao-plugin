using System.Text.Json;

namespace MaomaoApp.Api;

public sealed record CreateAccountRequest(string? Name, string? SellerId, string? ApiKey, bool? SetCurrent);

public sealed record ModelProviderRequest(string? Id, string? Name, string? ApiBase, string? ApiKey);

public sealed record SaveModelSettingsRequest(
    string? ApiBase,
    string? ApiKey,
    string? Model,
    string? ImageModel,
    List<ModelProviderRequest>? Providers,
    string? CurrentProviderId,
    string? ImageApiBase,
    string? ImageApiKey,
    List<ModelProviderRequest>? ImageProviders,
    string? CurrentImageProviderId);

public sealed record SaveAttributeFilterRequest(string? BlockedIds, string? DefaultValueIds, string? DefaultMapText, string? ScopedDefaultMapText);
public sealed record ModelChatRequest(string? ApiBase, string? ApiKey, string? Model, string? Prompt);
public sealed record ModelImageRequest(string? ApiBase, string? ApiKey, string? Model, string? Prompt, string? Size);
public sealed record ProductListWebRequest(string? OfferIds, string? ProductIds, int? Limit, string? LastId);
public sealed record OrderListWebRequest(string? Statuses, string? Since, string? To, int? Limit, int? Offset);
public sealed record CategoryTreeRequest(bool ForceRefresh = false);
public sealed record CategoryTranslateRequest(List<string>? Names);
public sealed record CategoryAttributesRequest(string? CategoryId, string? TypeId);
public sealed record CategoryAttributesFullRequest(string? CategoryId, string? TypeId, int? ValuesLimit, bool? IncludeValues);
public sealed record CategoryAttributeValuesRequest(string? CategoryId, string? TypeId, string? AttributeId, bool? ForceRefresh);
public sealed record CatalogInitRequest(bool ForceRefresh = false, bool UpdateOnly = false, bool FullCompare = false);
public sealed record AttributeValuePrewarmRequest(bool ForceRefresh = false, bool FullCompare = false);

public sealed record CategoryRecommendRequest(
    string? Title,
    string? Description,
    List<string>? Tags,
    string? ApiBase,
    string? ApiKey,
    string? Model);

public sealed record CategoryRequiredAutofillRequest(
    long DescriptionCategoryId,
    long? TypeId,
    string? ModelName,
    string? Title,
    string? Description,
    List<string>? Tags,
    JsonElement? Attributes,
    string? ApiBase,
    string? ApiKey,
    string? Model);

public sealed record UpdateDraftPayloadRequest(JsonElement Payload);
public sealed record DraftStatusUpdateRequest(string Status);
