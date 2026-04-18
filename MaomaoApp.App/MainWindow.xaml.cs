using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MaomaoApp.Core.Models;
using MaomaoApp.Core.Storage;

namespace MaomaoApp.App;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window, INotifyPropertyChanged
{
    private const string OzonBaseUrl = "https://api-seller.ozon.ru";
    private const string DefaultModelApiBase = "https://timesniper.club/v1";
    private const string DefaultModelApiKey = "sk-wn1otkHTMN03IBDte49KmSlRKzj6QLXLrT14sgM4Jdh8kXG5";
    private const string DefaultModelName = "gpt-5.1-codex";
    private const string ModelApiBaseSettingKey = "model.api_base";
    private const string ModelApiKeySettingKey = "model.api_key";
    private const string ModelNameSettingKey = "model.name";
    private readonly OzonAccountRepository _accountRepository;
    private readonly AppSettingRepository _appSettingRepository;
    private readonly HttpClient _httpClient = new();
    private readonly DraftRepository _draftRepository;
    private readonly string _imageCacheDir = Path.Combine(AppContext.BaseDirectory, "cache", "product-images");
    private readonly SemaphoreSlim _imageDownloadSemaphore = new(6, 6);
    private AccountItem? _selectedAccount;
    private string? _newName;
    private string? _newSellerId;
    private string? _newApiKey;
    private string _currentAccountDisplay = "未设置";
    private string _currentSellerIdDisplay = string.Empty;
    private OzonAccount? _currentAccount;
    private string? _productOfferIdFilter;
    private string? _productIdFilter;
    private string _productLimitText = "50";
    private string _productLastIdDisplay = "-";
    private string _productStatusMessage = "等待加载";
    private bool _isLoadingProducts;
    private int? _productTotal;
    private string? _orderStatusFilter;
    private string _orderLimitText = "50";
    private int _orderOffset;
    private string _orderStatusMessage = "等待加载";
    private bool _isLoadingOrders;
    private DateTime? _orderDateFrom;
    private DateTime? _orderDateTo;
    private bool _ordersAutoLoaded;
    private HttpListener? _listener;
    private CancellationTokenSource? _listenerCts;
    private string _collectStatusMessage = "等待采集";
    private string _draftStatusMessage = "等待加载";
    private string _draftCategoryStatusMessage = "未加载";
    private bool _isLoadingDraftCategories;
    private bool _isLoadingDrafts;
    private readonly Dictionary<string, List<DraftCategoryAttributeDefinition>> _draftCategoryAttributesCache = new();
    private readonly Dictionary<string, string> _categoryNameZhCache = new(StringComparer.Ordinal);
    private string _draftCategoryTreeRawJson = string.Empty;
    private DraftListItem? _editingDraft;
    private DraftListItem? _activeDraftEditItem;
    private bool _isDraftEditPageVisible;
    private readonly List<DraftCategoryNode> _draftCategoryRoots = new();
    private readonly List<DraftCategoryOptionItem> _draftCategoryOptionSource = new();
    private string _selectedSettingsSubMenu = "账号管理";
    private string _modelApiBase = DefaultModelApiBase;
    private string _modelApiKey = DefaultModelApiKey;
    private string _modelName = DefaultModelName;
    private string? _selectedDetectedModel;
    private string _modelStatusMessage = "未加载模型";
    private bool _isLoadingModels;
    private string _modelChatInput = "你好，请用俄语回复一句简短问候。";
    private string _modelChatOutput = string.Empty;
    private bool _isTestingModelChat;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        var database = new Database();
        database.EnsureCreated();
        _accountRepository = new OzonAccountRepository(database);
        _draftRepository = new DraftRepository(database);
        _appSettingRepository = new AppSettingRepository(database);

        Accounts = new ObservableCollection<AccountItem>();
        SettingsSubMenus = new ObservableCollection<string>(new[] { "账号管理", "模型管理" });
        AvailableModels = new ObservableCollection<string>();
        ProductItems = new ObservableCollection<ProductListItem>();
        OrderItems = new ObservableCollection<OrderListItem>();
        CollectedWebItems = new ObservableCollection<WebCollectItem>();
        DraftItems = new ObservableCollection<DraftListItem>();
        DraftCategoryOptions = new ObservableCollection<DraftCategoryOptionItem>();
        Directory.CreateDirectory(_imageCacheDir);
        OrderDateFrom = DateTime.Today.AddDays(-7);
        OrderDateTo = DateTime.Today;
        StartBridgeServer();
        ReloadAccounts();
        LoadDrafts();
        LoadModelSettings();
    }

    public ObservableCollection<AccountItem> Accounts { get; }
    public ObservableCollection<string> SettingsSubMenus { get; }
    public ObservableCollection<string> AvailableModels { get; }
    public ObservableCollection<ProductListItem> ProductItems { get; }
    public ObservableCollection<OrderListItem> OrderItems { get; }
    public ObservableCollection<WebCollectItem> CollectedWebItems { get; }
    public ObservableCollection<DraftListItem> DraftItems { get; }
    public ObservableCollection<DraftCategoryOptionItem> DraftCategoryOptions { get; private set; }
    public ObservableCollection<DraftCategoryNode> DraftCategoryTreeRoots { get; } = new();
    public IReadOnlyList<string> CurrencyCodeOptions { get; } = new[] { "CNY", "RUB", "USD", "EUR" };
    public IReadOnlyList<string> VatOptions { get; } = new[] { "0", "3", "4" };

    public AccountItem? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (Equals(value, _selectedAccount))
            {
                return;
            }

            _selectedAccount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    public bool HasSelection => SelectedAccount is not null;

    public string SelectedSettingsSubMenu
    {
        get => _selectedSettingsSubMenu;
        set
        {
            if (value == _selectedSettingsSubMenu)
            {
                return;
            }

            _selectedSettingsSubMenu = value;
            OnPropertyChanged();
        }
    }

    public string ModelApiBase
    {
        get => _modelApiBase;
        set
        {
            if (value == _modelApiBase)
            {
                return;
            }

            _modelApiBase = value;
            OnPropertyChanged();
        }
    }

    public string ModelApiKey
    {
        get => _modelApiKey;
        set
        {
            if (value == _modelApiKey)
            {
                return;
            }

            _modelApiKey = value;
            OnPropertyChanged();
        }
    }

    public string ModelName
    {
        get => _modelName;
        set
        {
            if (value == _modelName)
            {
                return;
            }

            _modelName = value;
            OnPropertyChanged();
        }
    }

    public string? SelectedDetectedModel
    {
        get => _selectedDetectedModel;
        set
        {
            if (value == _selectedDetectedModel)
            {
                return;
            }

            _selectedDetectedModel = value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                ModelName = value.Trim();
            }

            OnPropertyChanged();
        }
    }

    public string ModelStatusMessage
    {
        get => _modelStatusMessage;
        private set
        {
            if (value == _modelStatusMessage)
            {
                return;
            }

            _modelStatusMessage = value;
            OnPropertyChanged();
        }
    }

    public bool CanLoadModels => !_isLoadingModels;
    public bool CanRunModelChatTest => !_isTestingModelChat && !string.IsNullOrWhiteSpace(ModelChatInput);

    public string ModelChatInput
    {
        get => _modelChatInput;
        set
        {
            if (value == _modelChatInput)
            {
                return;
            }

            _modelChatInput = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRunModelChatTest));
        }
    }

    public string ModelChatOutput
    {
        get => _modelChatOutput;
        set
        {
            if (value == _modelChatOutput)
            {
                return;
            }

            _modelChatOutput = value;
            OnPropertyChanged();
        }
    }

    public string? ProductOfferIdFilter
    {
        get => _productOfferIdFilter;
        set
        {
            if (value == _productOfferIdFilter)
            {
                return;
            }

            _productOfferIdFilter = value;
            OnPropertyChanged();
        }
    }

    public string? ProductIdFilter
    {
        get => _productIdFilter;
        set
        {
            if (value == _productIdFilter)
            {
                return;
            }

            _productIdFilter = value;
            OnPropertyChanged();
        }
    }

    public string ProductLimitText
    {
        get => _productLimitText;
        set
        {
            if (value == _productLimitText)
            {
                return;
            }

            _productLimitText = value;
            OnPropertyChanged();
        }
    }

    public string ProductLastIdDisplay
    {
        get => _productLastIdDisplay;
        private set
        {
            if (value == _productLastIdDisplay)
            {
                return;
            }

            _productLastIdDisplay = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanLoadMoreProducts));
        }
    }

    public string ProductStatusMessage
    {
        get => _productStatusMessage;
        private set
        {
            if (value == _productStatusMessage)
            {
                return;
            }

            _productStatusMessage = value;
            OnPropertyChanged();
        }
    }

    public bool CanLoadProducts => !_isLoadingProducts;
    public bool CanLoadMoreProducts => !_isLoadingProducts && ProductLastIdDisplay != "-" && ProductLastIdDisplay != string.Empty;
    public string ProductTotalDisplay => _productTotal?.ToString() ?? "-";

    public string? OrderStatusFilter
    {
        get => _orderStatusFilter;
        set
        {
            if (value == _orderStatusFilter)
            {
                return;
            }

            _orderStatusFilter = value;
            OnPropertyChanged();
        }
    }

    public string OrderLimitText
    {
        get => _orderLimitText;
        set
        {
            if (value == _orderLimitText)
            {
                return;
            }

            _orderLimitText = value;
            OnPropertyChanged();
        }
    }

    public string OrderOffsetDisplay => _orderOffset.ToString();

    public string OrderStatusMessage
    {
        get => _orderStatusMessage;
        private set
        {
            if (value == _orderStatusMessage)
            {
                return;
            }

            _orderStatusMessage = value;
            OnPropertyChanged();
        }
    }

    public bool CanLoadOrders => !_isLoadingOrders;
    public bool CanLoadMoreOrders => !_isLoadingOrders && OrderItems.Count > 0;

    public DateTime? OrderDateFrom
    {
        get => _orderDateFrom;
        set
        {
            if (value == _orderDateFrom)
            {
                return;
            }

            _orderDateFrom = value;
            OnPropertyChanged();
        }
    }

    public DateTime? OrderDateTo
    {
        get => _orderDateTo;
        set
        {
            if (value == _orderDateTo)
            {
                return;
            }

            _orderDateTo = value;
            OnPropertyChanged();
        }
    }

    public string CollectStatusMessage
    {
        get => _collectStatusMessage;
        private set
        {
            if (value == _collectStatusMessage)
            {
                return;
            }

            _collectStatusMessage = value;
            OnPropertyChanged();
        }
    }

    public string DraftStatusMessage
    {
        get => _draftStatusMessage;
        private set
        {
            if (value == _draftStatusMessage)
            {
                return;
            }

            _draftStatusMessage = value;
            OnPropertyChanged();
        }
    }

    public string DraftCategoryStatusMessage
    {
        get => _draftCategoryStatusMessage;
        private set
        {
            if (value == _draftCategoryStatusMessage)
            {
                return;
            }

            _draftCategoryStatusMessage = value;
            OnPropertyChanged();
        }
    }

    public string DraftCountDisplay => DraftItems.Count.ToString();

    public DraftListItem? ActiveDraftEditItem
    {
        get => _activeDraftEditItem;
        private set
        {
            if (ReferenceEquals(value, _activeDraftEditItem))
            {
                return;
            }

            _activeDraftEditItem = value;
            OnPropertyChanged();
        }
    }

    public bool IsDraftEditPageVisible
    {
        get => _isDraftEditPageVisible;
        private set
        {
            if (value == _isDraftEditPageVisible)
            {
                return;
            }

            _isDraftEditPageVisible = value;
            OnPropertyChanged();
        }
    }

    public string CurrentAccountDisplay
    {
        get => _currentAccountDisplay;
        private set
        {
            if (value == _currentAccountDisplay)
            {
                return;
            }

            _currentAccountDisplay = value;
            OnPropertyChanged();
        }
    }

    public string CurrentSellerIdDisplay
    {
        get => _currentSellerIdDisplay;
        private set
        {
            if (value == _currentSellerIdDisplay)
            {
                return;
            }

            _currentSellerIdDisplay = value;
            OnPropertyChanged();
        }
    }

    public string? NewName
    {
        get => _newName;
        set
        {
            if (value == _newName)
            {
                return;
            }

            _newName = value;
            OnPropertyChanged();
        }
    }

    public string? NewSellerId
    {
        get => _newSellerId;
        set
        {
            if (value == _newSellerId)
            {
                return;
            }

            _newSellerId = value;
            OnPropertyChanged();
        }
    }

    public string? NewApiKey
    {
        get => _newApiKey;
        set
        {
            if (value == _newApiKey)
            {
                return;
            }

            _newApiKey = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        var sellerId = NewSellerId?.Trim();
        var apiKey = NewApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(sellerId) || string.IsNullOrWhiteSpace(apiKey))
        {
            MessageBox.Show(this, "请填写 Seller ID 和 API Key。", "缺少信息", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var setCurrent = Accounts.Count == 0;
        _accountRepository.Create(string.IsNullOrWhiteSpace(NewName) ? null : NewName.Trim(), sellerId, apiKey, setCurrent);

        NewName = string.Empty;
        NewSellerId = string.Empty;
        NewApiKey = string.Empty;

        ReloadAccounts();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAccount is null)
        {
            return;
        }

        var result = MessageBox.Show(this, "确定要删除选中的账号吗？", "删除账号", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK)
        {
            return;
        }

        _accountRepository.Delete(SelectedAccount.Id);
        ReloadAccounts();
    }

    private void SetCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAccount is null)
        {
            return;
        }

        _accountRepository.SetCurrent(SelectedAccount.Id);
        ReloadAccounts();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        ReloadAccounts();
    }

    private void SaveModelSettings_Click(object sender, RoutedEventArgs e)
    {
        var apiBase = string.IsNullOrWhiteSpace(ModelApiBase) ? DefaultModelApiBase : ModelApiBase.Trim();
        var apiKey = string.IsNullOrWhiteSpace(ModelApiKey) ? DefaultModelApiKey : ModelApiKey.Trim();
        var model = string.IsNullOrWhiteSpace(ModelName) ? DefaultModelName : ModelName.Trim();

        _appSettingRepository.Set(ModelApiBaseSettingKey, apiBase);
        _appSettingRepository.Set(ModelApiKeySettingKey, apiKey);
        _appSettingRepository.Set(ModelNameSettingKey, model);

        ModelApiBase = apiBase;
        ModelApiKey = apiKey;
        ModelName = model;
        ModelStatusMessage = "模型设置已保存";
    }

    private async void LoadAvailableModels_Click(object sender, RoutedEventArgs e)
    {
        var apiBase = string.IsNullOrWhiteSpace(ModelApiBase) ? DefaultModelApiBase : ModelApiBase.Trim();
        var apiKey = string.IsNullOrWhiteSpace(ModelApiKey) ? DefaultModelApiKey : ModelApiKey.Trim();
        if (string.IsNullOrWhiteSpace(apiBase) || string.IsNullOrWhiteSpace(apiKey))
        {
            ModelStatusMessage = "请先填写模型地址和 API Key";
            return;
        }

        _isLoadingModels = true;
        OnPropertyChanged(nameof(CanLoadModels));
        ModelStatusMessage = "正在加载可用模型...";

        try
        {
            var endpoint = NormalizeModelsEndpoint(apiBase);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Add("Authorization", $"Bearer {apiKey}");

            using var response = await _httpClient.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();

            var models = ParseModelIds(raw);
            if (!response.IsSuccessStatusCode)
            {
                var error = TryReadJsonErrorMessage(raw) ?? $"HTTP {(int)response.StatusCode}";
                throw new InvalidOperationException($"加载模型失败: {error}");
            }

            if (models.Count == 0)
            {
                throw new InvalidOperationException("未返回可用模型");
            }

            AvailableModels.Clear();
            foreach (var model in models)
            {
                AvailableModels.Add(model);
            }

            if (models.Contains(ModelName, StringComparer.Ordinal))
            {
                SelectedDetectedModel = ModelName;
            }
            else
            {
                SelectedDetectedModel = models[0];
                ModelName = models[0];
            }

            ModelStatusMessage = $"已加载 {models.Count} 个模型";
        }
        catch (Exception ex)
        {
            App.LogAppError($"加载模型列表失败: {ex.GetType().Name} {ex.Message}");
            ModelStatusMessage = ex.Message;
        }
        finally
        {
            _isLoadingModels = false;
            OnPropertyChanged(nameof(CanLoadModels));
        }
    }

    private async void TestModelChat_Click(object sender, RoutedEventArgs e)
    {
        var apiBase = string.IsNullOrWhiteSpace(ModelApiBase) ? DefaultModelApiBase : ModelApiBase.Trim();
        var apiKey = string.IsNullOrWhiteSpace(ModelApiKey) ? DefaultModelApiKey : ModelApiKey.Trim();
        var model = string.IsNullOrWhiteSpace(ModelName) ? DefaultModelName : ModelName.Trim();
        var prompt = ModelChatInput?.Trim();

        if (string.IsNullOrWhiteSpace(apiBase) || string.IsNullOrWhiteSpace(apiKey))
        {
            ModelStatusMessage = "请先填写模型地址和 API Key";
            return;
        }

        if (string.IsNullOrWhiteSpace(prompt))
        {
            ModelStatusMessage = "请先输入测试消息";
            return;
        }

        _isTestingModelChat = true;
        OnPropertyChanged(nameof(CanRunModelChatTest));
        ModelStatusMessage = "聊天测试请求中...";
        ModelChatOutput = string.Empty;

        try
        {
            var endpoint = NormalizeChatCompletionsEndpoint(apiBase);
            var body = new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = prompt
                    }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Add("Authorization", $"Bearer {apiKey}");
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var error = TryReadJsonErrorMessage(raw) ?? $"HTTP {(int)response.StatusCode}";
                throw new InvalidOperationException($"聊天测试失败: {error}");
            }

            var text = ExtractAssistantText(raw);
            ModelChatOutput = string.IsNullOrWhiteSpace(text) ? "(empty)" : text;
            ModelStatusMessage = "聊天测试成功";
        }
        catch (Exception ex)
        {
            App.LogAppError($"聊天测试失败: {ex.GetType().Name} {ex.Message}");
            ModelStatusMessage = ex.Message;
            ModelChatOutput = ex.Message;
        }
        finally
        {
            _isTestingModelChat = false;
            OnPropertyChanged(nameof(CanRunModelChatTest));
        }
    }

    private void ReloadDrafts_Click(object sender, RoutedEventArgs e)
    {
        LoadDrafts();
    }

    private async void LoadDraftCategories_Click(object sender, RoutedEventArgs e)
    {
        await LoadDraftCategoryTreeAsync(forceRefresh: true);
    }

    private void OpenDraftSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not string url || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            App.LogAppError($"打开草稿来源链接失败: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, "打开链接失败，请检查 URL 是否正确。", "打开失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenDraftEditPage(DraftListItem item)
    {
        _editingDraft = item;
        ActiveDraftEditItem = item;
        IsDraftEditPageVisible = true;
    }

    private void CloseDraftEditPage(bool discardChanges)
    {
        var editing = ActiveDraftEditItem;
        if (editing is not null)
        {
            if (discardChanges)
            {
                editing.CancelEdit();
            }
            else
            {
                editing.IsEditing = false;
            }
        }

        _editingDraft = null;
        ActiveDraftEditItem = null;
        IsDraftEditPageVisible = false;
    }

    private async void EditDraft_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftListItem item)
        {
            return;
        }

        if (DraftCategoryOptions.Count == 0)
        {
            await LoadDraftCategoryTreeAsync(forceRefresh: false);
        }

        item.BeginEdit();
        OpenDraftEditPage(item);
        SyncSelectedCategoryFromDraft(item);
        await EnsureDraftAttributeTemplateLoadedAsync(item, overwriteExistingRows: false);
    }

    private async void LoadDraftAttributeTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftListItem item)
        {
            return;
        }

        try
        {
            await EnsureDraftAttributeTemplateLoadedAsync(item, overwriteExistingRows: true);
        }
        catch (Exception ex)
        {
            App.LogAppError($"加载类目属性失败: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "加载属性失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AddDraftAttributeRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftListItem item)
        {
            return;
        }

        item.AddEmptyAttributeRow();
    }

    private void RemoveDraftAttributeRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftAttributeEditRow row)
        {
            return;
        }

        var owner = DraftItems.FirstOrDefault(draft => draft.Id == row.ParentDraftId);
        owner?.RemoveAttributeRow(row);
    }

    private async void DraftCategoryCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox combo
            || combo.DataContext is not DraftListItem item
            || combo.SelectedItem is not DraftCategoryOptionItem option)
        {
            return;
        }

        item.EditCategoryId = option.Id;
        if (!string.IsNullOrWhiteSpace(option.TypeId))
        {
            item.SetTypeIdFromCategory(option.TypeId);
        }

        await EnsureDraftAttributeTemplateLoadedAsync(item, overwriteExistingRows: true);
    }

    private async Task EnsureDraftAttributeTemplateLoadedAsync(DraftListItem item, bool overwriteExistingRows)
    {
        if (_currentAccount is null)
        {
            if (item.AttributeRows.Count == 0)
            {
                item.AddEmptyAttributeRow();
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(item.EditCategoryId))
        {
            if (item.AttributeRows.Count == 0)
            {
                item.AddEmptyAttributeRow();
            }
            return;
        }

        if (!long.TryParse(item.EditCategoryId, out var categoryIdNum) || categoryIdNum <= 0)
        {
            if (item.AttributeRows.Count == 0)
            {
                item.AddEmptyAttributeRow();
            }
            DraftCategoryStatusMessage = "description_category_id 不是有效数字，已跳过模板加载";
            return;
        }

        if (!overwriteExistingRows && item.AttributeRows.Count > 0)
        {
            return;
        }

        var key = $"{item.EditCategoryId}|{item.EditTypeId}";
        if (!_draftCategoryAttributesCache.TryGetValue(key, out var defs))
        {
            defs = await LoadDraftCategoryAttributesAsync(item.EditCategoryId, item.EditTypeId);
            _draftCategoryAttributesCache[key] = defs;
        }

        if (defs.Count == 0)
        {
            if (item.AttributeRows.Count == 0)
            {
                item.AddEmptyAttributeRow();
            }
            DraftCategoryStatusMessage = "该类目未返回属性模板，已提供可编辑空属性行";
            return;
        }

        item.SetAttributeTemplate(defs);
        DraftCategoryStatusMessage = $"已加载属性模板 {defs.Count} 项";
    }

    private void ResetCategoryTree(IEnumerable<DraftCategoryNode> roots)
    {
        DraftCategoryTreeRoots.Clear();
        foreach (var node in roots)
        {
            if (!string.IsNullOrWhiteSpace(node.Name) && _categoryNameZhCache.TryGetValue(node.Name, out var zhName))
            {
                node.DisplayName = BuildCategoryDisplayName(node.Name, zhName);
            }

            DraftCategoryTreeRoots.Add(node);
        }
    }

    private async void DraftCategoryTreeItem_Expanded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TreeViewItem item || item.DataContext is not DraftCategoryNode node)
        {
            return;
        }

        if (node.Children.Count == 0)
        {
            return;
        }

        var levelName = node.TypeId.Length > 0 ? "叶子" : "下级";
        await TranslateAndPersistLevelAsync(node.Children, levelName);
    }

    private void DraftCategoryTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not DraftCategoryNode node)
        {
            return;
        }

        if (node.Children.Count > 0 && string.IsNullOrWhiteSpace(node.TypeId))
        {
            _editingDraft?.ClearCategorySelection();
            return;
        }

        TryApplyCategorySelection(node);
    }

    private void TryApplyCategorySelection(DraftCategoryNode? node)
    {
        if (node is null || _editingDraft is null)
        {
            return;
        }

        if (!TryResolveCategoryPair(node, out var categoryId, out var typeId))
        {
            return;
        }

        _editingDraft.ApplyCategorySelection(categoryId, typeId);
        _ = EnsureDraftAttributeTemplateLoadedAsync(_editingDraft, overwriteExistingRows: true);
    }

    private bool TryResolveCategoryPair(DraftCategoryNode node, out string categoryId, out string typeId)
    {
        categoryId = string.Empty;
        typeId = string.Empty;

        if (string.IsNullOrWhiteSpace(node.TypeId))
        {
            return false;
        }

        var matched = DraftCategoryOptions.FirstOrDefault(o =>
            string.Equals(o.TypeId, node.TypeId, StringComparison.Ordinal) &&
            string.Equals(o.Id, node.Id, StringComparison.Ordinal));
        if (matched is not null)
        {
            categoryId = matched.Id;
            typeId = matched.TypeId;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(node.Id))
        {
            categoryId = node.Id;
            typeId = node.TypeId;
            return true;
        }

        return false;
    }

    private bool IsValidCategoryPair(string? categoryId, string? typeId)
    {
        if (string.IsNullOrWhiteSpace(categoryId) || string.IsNullOrWhiteSpace(typeId))
        {
            return false;
        }

        return DraftCategoryOptions.Any(o =>
            string.Equals(o.Id, categoryId.Trim(), StringComparison.Ordinal) &&
            string.Equals(o.TypeId, typeId.Trim(), StringComparison.Ordinal));
    }

    private void SyncSelectedCategoryFromDraft(DraftListItem item)
    {
        if (_draftCategoryRoots.Count == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(item.EditCategoryId))
        {
            return;
        }

        if (!TryFindCategoryPath(_draftCategoryRoots, item.EditCategoryId, item.EditTypeId, out var path))
        {
            return;
        }

        _ = TranslateAndPersistLevelAsync(_draftCategoryRoots, "一级");
        for (var i = 0; i < path.Count; i++)
        {
            if (path[i].Children.Count > 0)
            {
                _ = TranslateAndPersistLevelAsync(path[i].Children, $"{i + 2}级");
            }
        }
    }

    private async Task<Dictionary<string, string>> TranslateCategoryNamesAsync(IReadOnlyList<string> names)
    {
        var result = names.ToDictionary(name => name, name => name, StringComparer.Ordinal);
        var apiBase = string.IsNullOrWhiteSpace(ModelApiBase) ? DefaultModelApiBase : ModelApiBase.Trim();
        var apiKey = string.IsNullOrWhiteSpace(ModelApiKey) ? DefaultModelApiKey : ModelApiKey.Trim();
        var model = string.IsNullOrWhiteSpace(ModelName) ? DefaultModelName : ModelName.Trim();
        if (string.IsNullOrWhiteSpace(apiBase) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
        {
            return result;
        }

        var chunks = Chunk(names, 25);
        foreach (var chunk in chunks)
        {
            var translatedChunk = await TranslateCategoryNamesChunkAsync(apiBase, apiKey, model, chunk);
            foreach (var (key, value) in translatedChunk)
            {
                result[key] = string.IsNullOrWhiteSpace(value) ? key : value.Trim();
            }
        }

        return result;
    }

    private async Task<Dictionary<string, string>> TranslateCategoryNamesChunkAsync(string apiBase, string apiKey, string model, IReadOnlyList<string> names)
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

        using var response = await _httpClient.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var error = TryReadJsonErrorMessage(raw) ?? $"HTTP {(int)response.StatusCode}";
            App.LogAppError($"类目翻译请求失败: {error}");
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
        catch (Exception ex)
        {
            App.LogAppError($"解析类目翻译结果失败: {ex.GetType().Name} {ex.Message}");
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

    private static bool TryFindCategoryPath(IEnumerable<DraftCategoryNode> nodes, string categoryId, string? typeId, out List<DraftCategoryNode> path)
    {
        foreach (var node in nodes)
        {
            if (TryFindCategoryPath(node, categoryId, typeId, out path))
            {
                return true;
            }
        }

        path = new List<DraftCategoryNode>();
        return false;
    }

    private static bool TryFindCategoryPath(DraftCategoryNode node, string categoryId, string? typeId, out List<DraftCategoryNode> path)
    {
        if (!string.IsNullOrWhiteSpace(node.TypeId))
        {
            if (string.Equals(node.Id, categoryId, StringComparison.Ordinal) &&
                (string.IsNullOrWhiteSpace(typeId) || string.Equals(node.TypeId, typeId, StringComparison.Ordinal)))
            {
                path = new List<DraftCategoryNode> { node };
                return true;
            }
        }

        foreach (var child in node.Children)
        {
            if (TryFindCategoryPath(child, categoryId, typeId, out path))
            {
                path.Insert(0, node);
                return true;
            }
        }

        path = new List<DraftCategoryNode>();
        return false;
    }

    private void CancelDraftEdit_Click(object sender, RoutedEventArgs e)
    {
        var item = (sender as System.Windows.Controls.Button)?.CommandParameter as DraftListItem
                   ?? ActiveDraftEditItem;
        if (item is null)
        {
            return;
        }

        item.CancelEdit();
        CloseDraftEditPage(discardChanges: false);
    }

    private void SaveDraftEdit_Click(object sender, RoutedEventArgs e)
    {
        var item = (sender as System.Windows.Controls.Button)?.CommandParameter as DraftListItem
                   ?? ActiveDraftEditItem;
        if (item is null)
        {
            return;
        }

        try
        {
            if (!IsValidCategoryPair(item.EditCategoryId, item.EditTypeId))
            {
                MessageBox.Show(this, "类目无效：请在逐级类目下拉中选到具体叶子类目（带 type_id）。", "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!item.TryBuildUpdatedPayload(out var normalized, out var errorMessage))
            {
                MessageBox.Show(this, errorMessage ?? "草稿参数无效。", "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!_draftRepository.UpdatePayload(item.Id, normalized))
            {
                MessageBox.Show(this, "草稿不存在或已被删除。", "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                LoadDrafts();
                return;
            }

            var latest = _draftRepository.GetById(item.Id);
            if (latest is null)
            {
                LoadDrafts();
                return;
            }

            var index = DraftItems.IndexOf(item);
            var latestItem = DraftListItem.From(latest);
            if (index >= 0)
            {
                DraftItems[index] = latestItem;
            }
            else
            {
                DraftItems.Insert(0, latestItem);
            }

            DraftStatusMessage = "草稿已保存";
            OnPropertyChanged(nameof(DraftCountDisplay));
            CloseDraftEditPage(discardChanges: false);
        }
        catch (Exception ex)
        {
            App.LogAppError($"保存草稿失败: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteDraft_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftListItem item)
        {
            return;
        }

        var result = MessageBox.Show(this, "确定删除该草稿吗？删除后不可恢复。", "删除草稿", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            if (!_draftRepository.Delete(item.Id))
            {
                MessageBox.Show(this, "草稿不存在或已被删除。", "删除失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                LoadDrafts();
                return;
            }

            if (ActiveDraftEditItem is not null && ActiveDraftEditItem.Id == item.Id)
            {
                CloseDraftEditPage(discardChanges: false);
            }

            DraftItems.Remove(item);
            DraftStatusMessage = DraftItems.Count == 0 ? "暂无草稿" : "草稿已删除";
            OnPropertyChanged(nameof(DraftCountDisplay));
        }
        catch (Exception ex)
        {
            App.LogAppError($"删除草稿失败: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "删除失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void PublishDraft_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftListItem item)
        {
            return;
        }

        if (_currentAccount is null)
        {
            MessageBox.Show(this, "请先在设置中配置当前账号。", "未设置账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            if (!IsValidCategoryPair(item.EditCategoryId, item.EditTypeId))
            {
                MessageBox.Show(this, "类目无效：请在逐级类目下拉中选到具体叶子类目（带 type_id）。", "上架失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 上架前强制使用“当前编辑表单”重建 payload，确保 attributes 与型号字段一定带上。
            if (!item.TryBuildUpdatedPayload(out var latestPayloadJson, out var buildError))
            {
                MessageBox.Show(this, buildError ?? "草稿参数无效。", "上架失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _draftRepository.UpdatePayload(item.Id, latestPayloadJson);
            var root = JsonNode.Parse(latestPayloadJson) as JsonObject ?? new JsonObject();
            if (root["ozon_item"] is not JsonObject ozonItem)
            {
                MessageBox.Show(this, "草稿缺少 ozon_item 字段，无法上架。", "上架失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var importBody = new JsonObject
            {
                ["items"] = new JsonArray(ozonItem.DeepClone())
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/import");
            request.Headers.Add("Client-Id", _currentAccount.SellerId);
            request.Headers.Add("Api-Key", _currentAccount.ApiKey);
            request.Content = new StringContent(importBody.ToJsonString(), Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            var publishNode = new JsonObject
            {
                ["requested_at"] = DateTimeOffset.UtcNow.ToString("O"),
                ["import_response"] = ParseJsonOrRawNode(responseText)
            };

            var taskId = ExtractTaskId(responseText);
            if (!string.IsNullOrWhiteSpace(taskId))
            {
                publishNode["task_id"] = taskId;
            }

            var errors = new List<string>();
            if (!response.IsSuccessStatusCode)
            {
                errors.Add($"上架请求失败 {(int)response.StatusCode} {response.ReasonPhrase}");
                errors.AddRange(CollectErrorMessages(ParseJsonNodeSafely(responseText)));
            }

            if (!string.IsNullOrWhiteSpace(taskId))
            {
                var infoResult = await FetchImportInfoAsync(taskId);
                if (infoResult.InfoNode is not null)
                {
                    publishNode["info_response"] = infoResult.InfoNode;
                }

                publishNode["last_check_at"] = DateTimeOffset.UtcNow.ToString("O");
                errors.AddRange(infoResult.Errors);
            }

            var errorDistinct = errors
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var publishState = !response.IsSuccessStatusCode
                ? "request_failed"
                : errorDistinct.Count > 0 ? "has_errors" : "submitted";

            publishNode["state"] = publishState;
            var errorArray = new JsonArray();
            foreach (var err in errorDistinct)
            {
                errorArray.Add(err);
            }

            publishNode["errors"] = errorArray;
            root["ozon_publish"] = publishNode;

            var normalizedPayload = root.ToJsonString();
            _draftRepository.UpdatePayload(item.Id, normalizedPayload);
            _draftRepository.UpdateStatus(item.Id, publishState);

            var latest = _draftRepository.GetById(item.Id);
            if (latest is not null)
            {
                ReplaceDraftItem(item, latest);
            }

            DraftStatusMessage = publishState == "submitted" ? "上架请求已提交" : "上架请求已返回错误";
        }
        catch (Exception ex)
        {
            App.LogAppError($"草稿上架失败: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "上架失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RefreshDraftPublishStatus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not DraftListItem item)
        {
            return;
        }

        try
        {
            await RefreshDraftPublishStatusInternalAsync(item);
        }
        catch (Exception ex)
        {
            App.LogAppError($"查询上架状态失败: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "查询失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RefreshLatestPublishStatus_Click(object sender, RoutedEventArgs e)
    {
        var latest = DraftItems
            .Where(i => !string.IsNullOrWhiteSpace(i.PublishTaskId) && i.PublishTaskId != "-")
            .OrderByDescending(i => ParsePublishTime(i.PublishCheckedAt))
            .FirstOrDefault();
        if (latest is null)
        {
            DraftStatusMessage = "暂无可查询的上架任务";
            return;
        }

        await RefreshDraftPublishStatusInternalAsync(latest);
    }

    private static DateTime ParsePublishTime(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "-")
        {
            return DateTime.MinValue;
        }

        return DateTime.TryParse(value, out var dt) ? dt : DateTime.MinValue;
    }

    private async Task RefreshDraftPublishStatusInternalAsync(DraftListItem item)
    {
        if (_currentAccount is null)
        {
            MessageBox.Show(this, "请先在设置中配置当前账号。", "未设置账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(item.PublishTaskId) || item.PublishTaskId == "-")
        {
            DraftStatusMessage = "该草稿还没有 task_id";
            return;
        }

        var draft = _draftRepository.GetById(item.Id);
        if (draft is null)
        {
            LoadDrafts();
            return;
        }

        var root = JsonNode.Parse(draft.PayloadJson) as JsonObject ?? new JsonObject();
        var publishNode = root["ozon_publish"] as JsonObject ?? new JsonObject();
        var infoResult = await FetchImportInfoAsync(item.PublishTaskId);

        publishNode["task_id"] = item.PublishTaskId;
        publishNode["last_check_at"] = DateTimeOffset.UtcNow.ToString("O");
        if (infoResult.InfoNode is not null)
        {
            publishNode["info_response"] = infoResult.InfoNode;
        }

        var errors = infoResult.Errors
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var publishState = errors.Count > 0 ? "has_errors" : "checked";
        publishNode["state"] = publishState;
        var errorArray = new JsonArray();
        foreach (var err in errors)
        {
            errorArray.Add(err);
        }

        publishNode["errors"] = errorArray;

        root["ozon_publish"] = publishNode;
        var normalizedPayload = root.ToJsonString();
        _draftRepository.UpdatePayload(item.Id, normalizedPayload);
        _draftRepository.UpdateStatus(item.Id, publishState);

        var latest = _draftRepository.GetById(item.Id);
        if (latest is not null)
        {
            ReplaceDraftItem(item, latest);
        }

        DraftStatusMessage = errors.Count > 0
            ? $"offer_id {item.OfferId} 有上架错误"
            : $"offer_id {item.OfferId} 状态已刷新";
    }

    private void ReplaceDraftItem(DraftListItem oldItem, DraftItem latest)
    {
        var index = DraftItems.IndexOf(oldItem);
        var latestItem = DraftListItem.From(latest);
        if (index >= 0)
        {
            DraftItems[index] = latestItem;
        }
        else
        {
            DraftItems.Insert(0, latestItem);
        }

        OnPropertyChanged(nameof(DraftCountDisplay));
    }

    private void ReloadAccounts()
    {
        _currentAccount = null;
        Accounts.Clear();
        var allAccounts = _accountRepository.GetAll();
        foreach (var account in allAccounts)
        {
            Accounts.Add(AccountItem.From(account));
        }

        var current = allAccounts.FirstOrDefault(a => a.IsCurrent) ?? allAccounts.FirstOrDefault();
        _currentAccount = current;
        SelectedAccount = current is null ? null : Accounts.FirstOrDefault(a => a.Id == current.Id);
        CurrentAccountDisplay = current is null
            ? "未设置"
            : string.IsNullOrWhiteSpace(current.Name)
                ? $"Ozon {current.SellerId}"
                : current.Name!;
        CurrentSellerIdDisplay = current is null ? string.Empty : $"Seller ID: {current.SellerId}";

        if (current is not null && DraftCategoryOptions.Count == 0)
        {
            _ = LoadDraftCategoryTreeAsync(forceRefresh: false);
        }
    }

    private void LoadModelSettings()
    {
        var apiBase = _appSettingRepository.Get(ModelApiBaseSettingKey);
        var apiKey = _appSettingRepository.Get(ModelApiKeySettingKey);
        var model = _appSettingRepository.Get(ModelNameSettingKey);

        ModelApiBase = string.IsNullOrWhiteSpace(apiBase) ? DefaultModelApiBase : apiBase.Trim();
        ModelApiKey = string.IsNullOrWhiteSpace(apiKey) ? DefaultModelApiKey : apiKey.Trim();
        ModelName = string.IsNullOrWhiteSpace(model) ? DefaultModelName : model.Trim();
        ModelStatusMessage = "模型设置已加载";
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

    private static string ExtractAssistantText(string raw)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
        var root = doc.RootElement;

        if (root.TryGetProperty("choices", out var choices)
            && choices.ValueKind == JsonValueKind.Array
            && choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("content", out var content))
            {
                if (content.ValueKind == JsonValueKind.String)
                {
                    return content.GetString() ?? string.Empty;
                }

                if (content.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var part in content.EnumerateArray())
                    {
                        if (part.ValueKind == JsonValueKind.Object
                            && part.TryGetProperty("text", out var textElem)
                            && textElem.ValueKind == JsonValueKind.String)
                        {
                            sb.AppendLine(textElem.GetString());
                        }
                    }

                    return sb.ToString().Trim();
                }
            }
        }

        if (root.TryGetProperty("output_text", out var outputText) && outputText.ValueKind == JsonValueKind.String)
        {
            return outputText.GetString() ?? string.Empty;
        }

        return raw;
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

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private async void LoadProducts_Click(object sender, RoutedEventArgs e)
    {
        await LoadProductsAsync(append: false);
    }

    private async void LoadMoreProducts_Click(object sender, RoutedEventArgs e)
    {
        await LoadProductsAsync(append: true);
    }

    private async void LoadOrders_Click(object sender, RoutedEventArgs e)
    {
        await LoadOrdersAsync(append: false);
    }

    private async void LoadMoreOrders_Click(object sender, RoutedEventArgs e)
    {
        await LoadOrdersAsync(append: true);
    }

    private void CopyPostingNumber_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.CommandParameter is string value && !string.IsNullOrWhiteSpace(value))
        {
            Clipboard.SetText(value);
        }
    }

    private void CopyOfferId_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.CommandParameter is string value && !string.IsNullOrWhiteSpace(value))
        {
            Clipboard.SetText(value);
        }
    }

    private void CopyDraftPublishError_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not string value)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(value) || value == "-")
        {
            return;
        }

        Clipboard.SetText(value);
    }

    private async void NavListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_ordersAutoLoaded || _isLoadingOrders)
        {
            return;
        }

        var selected = NavListBox.SelectedItem as System.Windows.Controls.ListBoxItem;
        var tag = selected?.Tag?.ToString();
        if (!string.Equals(tag, "订单管理", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ordersAutoLoaded = true;
        await LoadOrdersAsync(append: false);
    }

    private async Task LoadProductsAsync(bool append)
    {
        if (_currentAccount is null)
        {
            MessageBox.Show(this, "请先在设置中添加并选择当前账号。", "未设置账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(ProductLimitText, out var limit) || limit <= 0)
        {
            MessageBox.Show(this, "Limit 请输入大于 0 的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isLoadingProducts = true;
        OnPropertyChanged(nameof(CanLoadProducts));
        OnPropertyChanged(nameof(CanLoadMoreProducts));

        try
        {
            if (!append)
            {
                ProductItems.Clear();
                ProductLastIdDisplay = "-";
            }

            ProductStatusMessage = "鍔犺浇涓?..";

            var offerIds = SplitIds(ProductOfferIdFilter);
            var productIds = SplitIds(ProductIdFilter);

            var filter = new ProductListFilter
            {
                OfferId = offerIds.Count == 0 ? null : offerIds,
                ProductId = productIds.Count == 0 ? null : productIds,
                Visibility = "ALL"
            };

            var requestBody = new ProductListRequest
            {
                Filter = filter,
                LastId = append ? (ProductLastIdDisplay == "-" ? string.Empty : ProductLastIdDisplay) : string.Empty,
                Limit = limit
            };

            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/list");
            message.Headers.Add("Client-Id", _currentAccount.SellerId);
            message.Headers.Add("Api-Key", _currentAccount.ApiKey);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var statusLine = $"璇锋眰澶辫触: {(int)response.StatusCode} {response.ReasonPhrase}";
                ProductStatusMessage = statusLine;
                App.LogAppError($"Ozon API {statusLine} | {responseText}");
                MessageBox.Show(this, responseText, "Ozon API 閿欒", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var data = JsonSerializer.Deserialize<ProductListResponse>(responseText, JsonOptions);
            var items = data?.Result?.Items ?? new List<ProductListItemDto>();
            foreach (var item in items)
            {
                ProductItems.Add(ProductListItem.From(item));
            }

            ProductLastIdDisplay = data?.Result?.LastId ?? "-";
            _productTotal = data?.Result?.Total;
            OnPropertyChanged(nameof(ProductTotalDisplay));
            ProductStatusMessage = _productTotal.HasValue
                ? $"宸插姞杞?{ProductItems.Count} / 鎬绘暟 {_productTotal.Value}"
                : $"宸插姞杞?{ProductItems.Count}";

            await LoadProductPicturesAsync(items);
            await LoadProductPricesAsync(items);
        }
        catch (Exception ex)
        {
            ProductStatusMessage = "鍔犺浇澶辫触";
            App.LogAppError($"鍔犺浇鍒楄〃寮傚父: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "鍔犺浇澶辫触", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isLoadingProducts = false;
            OnPropertyChanged(nameof(CanLoadProducts));
            OnPropertyChanged(nameof(CanLoadMoreProducts));
        }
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

    private void StartBridgeServer()
    {
        if (!HttpListener.IsSupported || _listener != null)
        {
            return;
        }

        _listenerCts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add("http://127.0.0.1:51888/");

        try
        {
            _listener.Start();
        }
        catch (Exception ex)
        {
            App.LogAppError($"启动采集服务失败: {ex.GetType().Name} {ex.Message}");
            return;
        }

        _ = Task.Run(() => ListenLoopAsync(_listenerCts.Token));
        Closed += (_, _) => StopBridgeServer();
    }

    private void StopBridgeServer()
    {
        try
        {
            _listenerCts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _listener = null;
            _listenerCts = null;
        }
    }

    private async Task ListenLoopAsync(CancellationToken token)
    {
        if (_listener == null)
        {
            return;
        }

        while (!token.IsCancellationRequested)
        {
            HttpListenerContext? context = null;
            try
            {
                context = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(context), token);
            }
            catch (Exception ex)
            {
                App.LogAppError($"采集服务异常: {ex.GetType().Name} {ex.Message}");
                await Task.Delay(500, token);
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        try
        {
            if (string.Equals(context.Request.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                await WriteEmptyResponse(context, 204);
                return;
            }

            var path = context.Request.Url?.AbsolutePath ?? string.Empty;
            if (path.Equals("/api/report", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding);
                var body = await reader.ReadToEndAsync();
                HandleReportPayload(body);
                await WriteJsonResponse(context, 200, "{\"ok\":true}");
                return;
            }

            if (path.Equals("/api/ozon/drafts", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding);
                var body = await reader.ReadToEndAsync();
                HandleDraftPayload(body);
                await WriteJsonResponse(context, 200, "{\"ok\":true}");
                return;
            }

            await WriteJsonResponse(context, 404, "{\"ok\":false}");
        }
        catch (Exception ex)
        {
            App.LogAppError($"采集处理失败: {ex.GetType().Name} {ex.Message}");
        }
    }

    private void HandleReportPayload(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var payload = TryGetProperty(root, "payload", out var payloadElement) ? payloadElement : root;
            var url = GetString(payload, "url") ?? "-";
            var title = GetString(payload, "title") ?? "-";

            Application.Current.Dispatcher.Invoke(() =>
            {
                CollectedWebItems.Insert(0, new WebCollectItem
                {
                    Title = title,
                    Url = url,
                    TimeDisplay = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                });
                CollectStatusMessage = "已采集";
            });
        }
        catch (Exception ex)
        {
            App.LogAppError($"解析采集数据失败: {ex.GetType().Name} {ex.Message}");
        }
    }

    private void HandleDraftPayload(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var payload = TryGetProperty(root, "payload", out var payloadElement) ? payloadElement : root;
            var payloadJson = JsonSerializer.Serialize(payload);
            var source = GetString(root, "source") ?? "plugin";
            var draft = _draftRepository.Create(source, payloadJson, "draft");
            var draftItem = DraftListItem.From(draft);

            Application.Current.Dispatcher.Invoke(() =>
            {
                DraftItems.Insert(0, draftItem);
                DraftStatusMessage = "已接收草稿";
                OnPropertyChanged(nameof(DraftCountDisplay));
            });
        }
        catch (Exception ex)
        {
            App.LogAppError($"解析草稿失败: {ex.GetType().Name} {ex.Message}");
        }
    }

    private void LoadDrafts()
    {
        if (_isLoadingDrafts)
        {
            return;
        }

        _isLoadingDrafts = true;
        try
        {
            CloseDraftEditPage(discardChanges: false);
            DraftItems.Clear();
            var drafts = _draftRepository.List(200);
            foreach (var draft in drafts)
            {
                DraftItems.Add(DraftListItem.From(draft));
            }

            DraftStatusMessage = drafts.Count == 0 ? "暂无草稿" : "草稿已加载";
            OnPropertyChanged(nameof(DraftCountDisplay));
        }
        catch (Exception ex)
        {
            DraftStatusMessage = "草稿加载失败";
            App.LogAppError($"草稿加载失败: {ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            _isLoadingDrafts = false;
        }
    }

    private async Task LoadDraftCategoryTreeAsync(bool forceRefresh)
    {
        if (_isLoadingDraftCategories)
        {
            return;
        }

        if (_currentAccount is null)
        {
            MessageBox.Show(this, "请先在设置中配置当前账号。", "未设置账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isLoadingDraftCategories = true;
        DraftCategoryStatusMessage = forceRefresh ? "加载官方类目树..." : "加载本地类目树...";
        try
        {
            if (!forceRefresh && await TryLoadDraftCategoryTreeFromCacheAsync())
            {
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/description-category/tree");
            request.Headers.Add("Client-Id", _currentAccount.SellerId);
            request.Headers.Add("Api-Key", _currentAccount.ApiKey);
            request.Content = new StringContent("{\"language\":\"DEFAULT\"}", Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                DraftCategoryStatusMessage = "类目树加载失败";
                App.LogAppError($"加载类目树失败: {(int)response.StatusCode} {response.ReasonPhrase} | {responseText}");
                MessageBox.Show(this, responseText, "加载类目树失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            DraftCategoryStatusMessage = "解析类目树...";
            var parsed = await ParseCategoryTreeResponseAsync(responseText);
            _draftCategoryTreeRawJson = responseText;
            ApplyCategoryTreeToUi(parsed.options, parsed.tree);
            _ = SaveDraftCategoryTreeCacheAsync(_draftCategoryTreeRawJson, _categoryNameZhCache);
            if (DraftCategoryTreeRoots.Count > 0)
            {
                await TranslateAndPersistLevelAsync(DraftCategoryTreeRoots, "一级");
            }

            DraftCategoryStatusMessage = DraftCategoryOptions.Count == 0
                ? "类目树为空"
                : $"类目树已加载 {DraftCategoryOptions.Count} 项";
        }
        catch (Exception ex)
        {
            DraftCategoryStatusMessage = "类目树加载异常";
            App.LogAppError($"加载类目树异常: {ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            _isLoadingDraftCategories = false;
        }
    }

    private async Task<(List<DraftCategoryOptionItem> options, List<DraftCategoryNode> tree)> ParseCategoryTreeResponseAsync(string responseText)
    {
        return await Task.Run(() =>
        {
            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;
            var nodes = root;
            if (TryGetProperty(root, "result", out var result))
            {
                nodes = result;
            }

            var list = new List<DraftCategoryOptionItem>();
            TraverseCategoryNodes(nodes, string.Empty, list, null);
            var tree = BuildCategoryNodes(nodes, null);
            return (list.OrderBy(o => o.DisplayPath, StringComparer.Ordinal).ToList(), tree);
        });
    }

    private async Task<bool> TryLoadDraftCategoryTreeFromCacheAsync()
    {
        if (_currentAccount is null)
        {
            return false;
        }

        var key = GetDraftCategoryCacheKey(_currentAccount.SellerId);
        var cached = _appSettingRepository.Get(key);
        if (string.IsNullOrWhiteSpace(cached))
        {
            return false;
        }

        try
        {
            var model = JsonSerializer.Deserialize<DraftCategoryTreeCacheModel>(cached, JsonOptions);
            if (model is null || string.IsNullOrWhiteSpace(model.ResponseJson))
            {
                return false;
            }

            _draftCategoryTreeRawJson = model.ResponseJson;
            var parsed = await ParseCategoryTreeResponseAsync(model.ResponseJson);
            var zhMap = model.NameZhMap ?? new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in zhMap)
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                {
                    _categoryNameZhCache[k] = v;
                }
            }

            ApplyTranslatedNamesToTree(parsed.tree, _categoryNameZhCache);
            var options = BuildTranslatedCategoryOptions(parsed.options, _categoryNameZhCache);
            ApplyCategoryTreeToUi(options, parsed.tree);
            if (DraftCategoryTreeRoots.Count > 0)
            {
                _ = TranslateAndPersistLevelAsync(DraftCategoryTreeRoots, "一级");
            }
            DraftCategoryStatusMessage = $"已加载本地类目树 {options.Count} 项";
            return true;
        }
        catch (Exception ex)
        {
            App.LogAppError($"读取本地类目树缓存失败: {ex.GetType().Name} {ex.Message}");
            return false;
        }
    }

    private async Task TranslateAndPersistLevelAsync(IEnumerable<DraftCategoryNode> levelNodes, string levelName)
    {
        var names = levelNodes
            .Select(n => n.Name?.Trim())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .Select(n => n!)
            .ToList();
        if (names.Count == 0)
        {
            return;
        }

        var pendingNames = names.Where(n => !_categoryNameZhCache.ContainsKey(n)).ToList();
        if (pendingNames.Count > 0)
        {
            DraftCategoryStatusMessage = $"正在翻译{levelName}类目 {pendingNames.Count} 项...";
            var translated = await TranslateCategoryNamesAsync(pendingNames);
            foreach (var name in pendingNames)
            {
                if (!translated.TryGetValue(name, out var zh) || string.IsNullOrWhiteSpace(zh))
                {
                    zh = name;
                }

                _categoryNameZhCache[name] = zh;
            }

            _ = SaveDraftCategoryTreeCacheAsync(_draftCategoryTreeRawJson, _categoryNameZhCache);
        }

        foreach (var node in levelNodes)
        {
            if (string.IsNullOrWhiteSpace(node.Name))
            {
                continue;
            }

            _categoryNameZhCache.TryGetValue(node.Name, out var zhName);
            node.DisplayName = BuildCategoryDisplayName(node.Name, zhName);
        }

        // Avoid rebuilding the full flattened options list on every level selection.
    }

    private static void ApplyTranslatedNamesToTree(IEnumerable<DraftCategoryNode> roots, IReadOnlyDictionary<string, string> zhMap)
    {
        foreach (var node in roots)
        {
            zhMap.TryGetValue(node.Name, out var zhName);
            node.DisplayName = BuildCategoryDisplayName(node.Name, zhName);
            ApplyTranslatedNamesToTree(node.Children, zhMap);
        }
    }

    private static List<DraftCategoryOptionItem> BuildTranslatedCategoryOptions(IEnumerable<DraftCategoryOptionItem> options, IReadOnlyDictionary<string, string> zhMap)
    {
        var output = new List<DraftCategoryOptionItem>();
        foreach (var option in options)
        {
            var zhPath = TranslateCategoryPath(option.DisplayPath, zhMap);
            var zhName = zhMap.TryGetValue(option.Name, out var zhn) && !string.IsNullOrWhiteSpace(zhn) ? zhn : option.Name;
            output.Add(new DraftCategoryOptionItem
            {
                Id = option.Id,
                Name = option.Name,
                NameZh = zhName,
                TypeId = option.TypeId,
                DisplayPath = zhPath,
                DisplayText = $"{zhPath}  [cid:{option.Id} | tid:{option.TypeId}]"
            });
        }

        return output.OrderBy(o => o.DisplayPath, StringComparer.Ordinal).ToList();
    }

    private static string TranslateCategoryPath(string sourcePath, IReadOnlyDictionary<string, string> zhMap)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return sourcePath;
        }

        var parts = sourcePath.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (zhMap.TryGetValue(parts[i], out var zh) && !string.IsNullOrWhiteSpace(zh))
            {
                parts[i] = zh;
            }
        }

        return string.Join(" / ", parts);
    }

    private void ApplyCategoryTreeToUi(List<DraftCategoryOptionItem> options, List<DraftCategoryNode> tree)
    {
        _draftCategoryOptionSource.Clear();
        _draftCategoryOptionSource.AddRange(options.Select(static o => new DraftCategoryOptionItem
        {
            Id = o.Id,
            Name = o.Name,
            NameZh = o.NameZh,
            TypeId = o.TypeId,
            DisplayPath = o.DisplayPath,
            DisplayText = o.DisplayText
        }));
        DraftCategoryOptions = new ObservableCollection<DraftCategoryOptionItem>(BuildTranslatedCategoryOptions(_draftCategoryOptionSource, _categoryNameZhCache));
        OnPropertyChanged(nameof(DraftCategoryOptions));
        _draftCategoryRoots.Clear();
        _draftCategoryRoots.AddRange(tree);
        ResetCategoryTree(_draftCategoryRoots);
    }

    private Task SaveDraftCategoryTreeCacheAsync(string responseJson, IReadOnlyDictionary<string, string> zhMap)
    {
        if (_currentAccount is null || string.IsNullOrWhiteSpace(responseJson))
        {
            return Task.CompletedTask;
        }
        var sellerId = _currentAccount.SellerId;
        var snapshot = zhMap.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        return Task.Run(() =>
        {
            try
            {
                var key = GetDraftCategoryCacheKey(sellerId);
                var model = new DraftCategoryTreeCacheModel
                {
                    ResponseJson = responseJson,
                    NameZhMap = snapshot,
                    SavedAt = DateTimeOffset.UtcNow
                };
                var json = JsonSerializer.Serialize(model, JsonOptions);
                _appSettingRepository.Set(key, json);
            }
            catch (Exception ex)
            {
                App.LogAppError($"保存本地类目树缓存失败: {ex.GetType().Name} {ex.Message}");
            }
        });
    }

    private static string GetDraftCategoryCacheKey(string sellerId)
        => $"draft.category.tree.cache.{sellerId}";

    private static void TraverseCategoryNodes(JsonElement node, string parentPath, List<DraftCategoryOptionItem> result, string? currentCategoryId)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray())
            {
                TraverseCategoryNodes(child, parentPath, result, currentCategoryId);
            }

            return;
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var id = GetString(node, "description_category_id")
                 ?? GetString(node, "category_id")
                 ?? GetString(node, "id");
        var name = GetString(node, "category_name")
                   ?? GetString(node, "description_category_name")
                   ?? GetString(node, "name")
                   ?? GetString(node, "title");
        var typeId = GetString(node, "type_id");
        var typeName = GetString(node, "type_name");
        var nextCategoryId = string.IsNullOrWhiteSpace(id) ? currentCategoryId : id;
        var currentPath = string.IsNullOrWhiteSpace(name)
            ? parentPath
            : string.IsNullOrWhiteSpace(parentPath) ? name! : $"{parentPath} / {name}";

        if (!string.IsNullOrWhiteSpace(typeId) && !string.IsNullOrWhiteSpace(nextCategoryId) && !string.IsNullOrWhiteSpace(typeName))
        {
            var sourcePath = string.IsNullOrWhiteSpace(currentPath) ? typeName! : $"{currentPath} / {typeName}";
            result.Add(new DraftCategoryOptionItem
            {
                Id = nextCategoryId!,
                Name = typeName!,
                NameZh = typeName!,
                TypeId = typeId!,
                DisplayPath = sourcePath,
                DisplayText = $"{sourcePath}  [cid:{nextCategoryId} | tid:{typeId}]"
            });
        }

        if (TryGetProperty(node, "children", out var children))
        {
            TraverseCategoryNodes(children, currentPath, result, nextCategoryId);
        }
        else if (TryGetProperty(node, "description_categories", out var categories))
        {
            TraverseCategoryNodes(categories, currentPath, result, nextCategoryId);
        }
    }

    private static List<DraftCategoryNode> BuildCategoryNodes(JsonElement node, string? fallbackCategoryId)
    {
        var output = new List<DraftCategoryNode>();
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray())
            {
                output.AddRange(BuildCategoryNodes(child, fallbackCategoryId));
            }

            return output;
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            return output;
        }

        var id = GetString(node, "description_category_id")
                 ?? GetString(node, "category_id")
                 ?? GetString(node, "id");
        var name = GetString(node, "category_name")
                   ?? GetString(node, "description_category_name")
                   ?? GetString(node, "name")
                   ?? GetString(node, "title");
        var categoryId = string.IsNullOrWhiteSpace(id) ? fallbackCategoryId : id;

        var currentNode = new DraftCategoryNode
        {
            Id = categoryId ?? string.Empty,
            Name = name ?? string.Empty,
            DisplayName = name ?? string.Empty
        };

        if (TryGetProperty(node, "children", out var children))
        {
            foreach (var child in BuildCategoryNodes(children, categoryId))
            {
                currentNode.Children.Add(child);
            }
        }
        else if (TryGetProperty(node, "description_categories", out var categories))
        {
            foreach (var child in BuildCategoryNodes(categories, categoryId))
            {
                currentNode.Children.Add(child);
            }
        }

        var typeId = GetString(node, "type_id");
        var typeName = GetString(node, "type_name");
        if (!string.IsNullOrWhiteSpace(typeId) && !string.IsNullOrWhiteSpace(typeName))
        {
            currentNode.Children.Add(new DraftCategoryNode
            {
                Id = categoryId ?? string.Empty,
                Name = typeName!,
                DisplayName = typeName!,
                TypeId = typeId!
            });
        }

        if (string.IsNullOrWhiteSpace(currentNode.Name))
        {
            // Some API nodes are wrappers without category_name; collapse them to avoid fake empty levels.
            foreach (var child in currentNode.Children)
            {
                output.Add(child);
            }

            return output;
        }

        if (!string.IsNullOrWhiteSpace(currentNode.Name) || currentNode.Children.Count > 0)
        {
            output.Add(currentNode);
        }

        return output;
    }

    private static string BuildCategoryDisplayName(string sourceName, string? zhName)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            return sourceName;
        }

        if (string.IsNullOrWhiteSpace(zhName) || string.Equals(zhName, sourceName, StringComparison.OrdinalIgnoreCase))
        {
            return sourceName;
        }

        return $"{zhName} / {sourceName}";
    }

    private static string NormalizePositiveNumber(string? value, string defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        var trimmed = value.Trim();
        if (!double.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) || n <= 0)
        {
            return defaultValue;
        }

        return trimmed;
    }

    private async Task<List<DraftCategoryAttributeDefinition>> LoadDraftCategoryAttributesAsync(string categoryId, string? typeId)
    {
        var defaultDefs = await LoadDraftCategoryAttributesByLanguageAsync(categoryId, typeId, "DEFAULT");
        List<DraftCategoryAttributeDefinition> englishDefs;
        try
        {
            englishDefs = await LoadDraftCategoryAttributesByLanguageAsync(categoryId, typeId, "EN");
        }
        catch
        {
            englishDefs = new List<DraftCategoryAttributeDefinition>();
        }

        if (defaultDefs.Count == 0 && englishDefs.Count > 0)
        {
            return englishDefs;
        }

        if (defaultDefs.Count == 0)
        {
            return defaultDefs;
        }

        var englishMap = englishDefs
            .Where(d => !string.IsNullOrWhiteSpace(d.Id) && !string.IsNullOrWhiteSpace(d.Name))
            .GroupBy(d => d.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);

        var merged = new List<DraftCategoryAttributeDefinition>(defaultDefs.Count);
        foreach (var d in defaultDefs)
        {
            englishMap.TryGetValue(d.Id, out var enName);
            merged.Add(new DraftCategoryAttributeDefinition
            {
                Id = d.Id,
                Name = d.Name,
                EnglishName = enName ?? string.Empty,
                IsRequired = d.IsRequired,
                IsCollection = d.IsCollection,
                DictionaryId = d.DictionaryId
            });
        }

        return merged;
    }

    private async Task<List<DraftCategoryAttributeDefinition>> LoadDraftCategoryAttributesByLanguageAsync(string categoryId, string? typeId, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/description-category/attribute");
        request.Headers.Add("Client-Id", _currentAccount!.SellerId);
        request.Headers.Add("Api-Key", _currentAccount.ApiKey);

        var body = new Dictionary<string, object?>
        {
            ["description_category_id"] = TryParseLong(categoryId),
            ["language"] = language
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
            throw new InvalidOperationException($"加载类目属性失败: {(int)response.StatusCode} {response.ReasonPhrase}\n{responseText}");
        }

        using var doc = JsonDocument.Parse(responseText);
        var root = doc.RootElement;
        var items = root;
        if (TryGetProperty(root, "result", out var result))
        {
            items = result;
        }

        var output = new List<DraftCategoryAttributeDefinition>();
        if (items.ValueKind != JsonValueKind.Array)
        {
            return output;
        }

        foreach (var item in items.EnumerateArray())
        {
            var id = GetString(item, "id");
            var name = GetString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            output.Add(new DraftCategoryAttributeDefinition
            {
                Id = id!,
                Name = name!,
                IsRequired = GetBool(item, "is_required") || GetBool(item, "required"),
                IsCollection = GetBool(item, "is_collection"),
                DictionaryId = GetString(item, "dictionary_id")
            });
        }

        return output;
    }

    private static long TryParseLong(string value)
        => long.TryParse(value, out var n) ? n : 0L;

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
            JsonValueKind.String => bool.TryParse(value.GetString(), out var b) && b,
            _ => false
        };
    }

    private static async Task WriteJsonResponse(HttpListenerContext context, int statusCode, string content)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        context.Response.Headers["Access-Control-Allow-Origin"] = "*";
        context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
        context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        var buffer = Encoding.UTF8.GetBytes(content);
        await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        context.Response.OutputStream.Close();
    }

    private static Task WriteEmptyResponse(HttpListenerContext context, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        context.Response.Headers["Access-Control-Allow-Origin"] = "*";
        context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
        context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        context.Response.OutputStream.Close();
        return Task.CompletedTask;
    }

    private async Task<(JsonNode? InfoNode, List<string> Errors)> FetchImportInfoAsync(string taskId)
    {
        var errors = new List<string>();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v1/product/import/info");
        request.Headers.Add("Client-Id", _currentAccount!.SellerId);
        request.Headers.Add("Api-Key", _currentAccount.ApiKey);

        JsonNode taskIdNode = long.TryParse(taskId, out var taskIdLong)
            ? JsonValue.Create(taskIdLong)!
            : JsonValue.Create(taskId)!;
        var body = new JsonObject
        {
            ["task_id"] = taskIdNode
        };
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            errors.Add($"状态查询失败 {(int)response.StatusCode} {response.ReasonPhrase}");
            errors.AddRange(CollectErrorMessages(ParseJsonNodeSafely(responseText)));
            return (ParseJsonOrRawNode(responseText), errors);
        }

        var infoNode = ParseJsonOrRawNode(responseText);
        errors.AddRange(CollectErrorMessages(infoNode));
        return (infoNode, errors);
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

    private static JsonNode? ParseJsonNodeSafely(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch
        {
            return null;
        }
    }

    private static JsonNode ParseJsonOrRawNode(string text)
    {
        try
        {
            return JsonNode.Parse(text) ?? new JsonObject();
        }
        catch
        {
            return new JsonObject
            {
                ["raw"] = text
            };
        }
    }

    private static List<string> CollectErrorMessages(JsonNode? node)
    {
        var output = new List<string>();
        if (node is null)
        {
            return output;
        }

        static string? NodeString(JsonNode? n)
        {
            if (n is null)
            {
                return null;
            }

            if (n is JsonValue v)
            {
                if (v.TryGetValue<string>(out var s))
                {
                    return s;
                }

                if (v.TryGetValue<long>(out var l))
                {
                    return l.ToString(CultureInfo.InvariantCulture);
                }

                if (v.TryGetValue<double>(out var d))
                {
                    return d.ToString(CultureInfo.InvariantCulture);
                }

                if (v.TryGetValue<bool>(out var b))
                {
                    return b ? "true" : "false";
                }
            }

            return n.ToJsonString();
        }

        static string FirstNonEmpty(params string?[] values)
            => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? string.Empty;

        if (node is JsonObject root)
        {
            var resultNode = root["result"] as JsonObject;
            var items = (resultNode?["items"] as JsonArray) ?? (root["items"] as JsonArray);
            if (items is not null)
            {
                foreach (var itemNode in items.OfType<JsonObject>())
                {
                    var offerId = FirstNonEmpty(
                        NodeString(itemNode["offer_id"]),
                        NodeString(itemNode["offerId"]),
                        NodeString(itemNode["offer"]),
                        NodeString(itemNode["sku"]));
                    var productId = FirstNonEmpty(NodeString(itemNode["product_id"]), NodeString(itemNode["productId"]));
                    var itemPrefix = string.Empty;
                    if (!string.IsNullOrWhiteSpace(offerId) || !string.IsNullOrWhiteSpace(productId))
                    {
                        itemPrefix = $"offer_id={offerId}";
                        if (!string.IsNullOrWhiteSpace(productId))
                        {
                            itemPrefix += $", product_id={productId}";
                        }
                        itemPrefix += " | ";
                    }

                    var errorsNode = (itemNode["errors"] as JsonArray)
                                     ?? (itemNode["item_errors"] as JsonArray)
                                     ?? (itemNode["reasons"] as JsonArray);
                    if (errorsNode is null)
                    {
                        continue;
                    }

                    foreach (var errorNode in errorsNode)
                    {
                        if (errorNode is JsonObject err)
                        {
                            var message = FirstNonEmpty(
                                NodeString(err["message"]),
                                NodeString(err["error"]),
                                NodeString(err["description"]),
                                NodeString(err["reason"]),
                                NodeString(err["detail"]),
                                NodeString(err["hint"]),
                                NodeString(err["user_message"]));
                            var field = FirstNonEmpty(
                                NodeString(err["field"]),
                                NodeString(err["field_name"]),
                                NodeString(err["attribute_name"]),
                                NodeString(err["attribute_id"]),
                                NodeString(err["parameter"]));
                            var code = FirstNonEmpty(NodeString(err["code"]), NodeString(err["error_code"]));

                            var detail = string.Empty;
                            if (!string.IsNullOrWhiteSpace(field))
                            {
                                detail += $"字段={field}";
                            }

                            if (!string.IsNullOrWhiteSpace(code))
                            {
                                detail += string.IsNullOrWhiteSpace(detail) ? $"代码={code}" : $", 代码={code}";
                            }

                            if (string.IsNullOrWhiteSpace(message))
                            {
                                message = NodeString(errorNode) ?? string.Empty;
                            }

                            var line = string.IsNullOrWhiteSpace(detail)
                                ? $"{itemPrefix}{message}"
                                : $"{itemPrefix}{detail} | {message}";
                            if (!string.IsNullOrWhiteSpace(line))
                            {
                                output.Add(line.Trim());
                            }

                            continue;
                        }

                        var raw = NodeString(errorNode);
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            output.Add($"{itemPrefix}{raw}".Trim());
                        }
                    }
                }
            }
        }

        void Visit(JsonNode? n, string keyHint, int depth)
        {
            if (n is null || depth > 10)
            {
                return;
            }

            if (n is JsonValue value)
            {
                if ((keyHint.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                    keyHint.Contains("message", StringComparison.OrdinalIgnoreCase) ||
                    keyHint.Contains("required", StringComparison.OrdinalIgnoreCase) ||
                    keyHint.Contains("ошиб", StringComparison.OrdinalIgnoreCase) ||
                    keyHint.Contains("обяз", StringComparison.OrdinalIgnoreCase)) &&
                    value.TryGetValue<string>(out var s) &&
                    !string.IsNullOrWhiteSpace(s))
                {
                    output.Add(s.Trim());
                }

                return;
            }

            if (n is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    Visit(item, keyHint, depth + 1);
                }

                return;
            }

            if (n is JsonObject obj)
            {
                foreach (var pair in obj)
                {
                    Visit(pair.Value, pair.Key ?? string.Empty, depth + 1);
                }
            }
        }

        Visit(node, string.Empty, 0);
        return output.Distinct(StringComparer.Ordinal).ToList();
    }

    private static List<string> SplitStatus(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new List<string>();
        }

        return input
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => value.ToLowerInvariant())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private async Task LoadProductPicturesAsync(List<ProductListItemDto> items)
    {
        var productIds = items
            .Where(i => i.ProductId.HasValue)
            .Select(i => i.ProductId!.Value.ToString())
            .Distinct()
            .ToList();

        if (productIds.Count == 0)
        {
            return;
        }

        var requestBody = new ProductPicturesRequest
        {
            ProductId = productIds
        };

        try
        {
            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v2/product/pictures/info");
            message.Headers.Add("Client-Id", _currentAccount!.SellerId);
            message.Headers.Add("Api-Key", _currentAccount.ApiKey);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                App.LogAppError($"Ozon API 鍥剧墖璇锋眰澶辫触: {(int)response.StatusCode} {response.ReasonPhrase} | {responseText}");
                return;
            }

            var data = JsonSerializer.Deserialize<ProductPicturesResponse>(responseText, JsonOptions);
            var map = data?.Items?
                .Where(i => i.ProductId.HasValue && i.PrimaryPhoto is { Count: > 0 })
                .ToDictionary(i => i.ProductId!.Value.ToString(), i => i.PrimaryPhoto![0])
                ?? new Dictionary<string, string>();

            var tasks = new List<Task>();
            foreach (var item in ProductItems)
            {
                if (!map.TryGetValue(item.ProductId, out var url))
                {
                    continue;
                }

                tasks.Add(LoadAndBindImageAsync(item, url));
            }

            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            App.LogAppError($"鍔犺浇涓诲浘澶辫触: {ex.GetType().Name} {ex.Message}");
        }
    }

    private async Task LoadOrdersAsync(bool append)
    {
        if (_currentAccount is null)
        {
            MessageBox.Show(this, "请先在设置中添加并选择当前账号。", "未设置账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(OrderLimitText, out var limit) || limit <= 0)
        {
            MessageBox.Show(this, "Limit 请输入大于 0 的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isLoadingOrders = true;
        OnPropertyChanged(nameof(CanLoadOrders));
        OnPropertyChanged(nameof(CanLoadMoreOrders));

        try
        {
            if (!append)
            {
                OrderItems.Clear();
                _orderOffset = 0;
                OnPropertyChanged(nameof(OrderOffsetDisplay));
            }

            OrderStatusMessage = "加载中...";

            var statuses = SplitStatus(OrderStatusFilter);
            var since = FormatUtcDate(OrderDateFrom ?? DateTime.Today.AddDays(-7));
            var to = FormatUtcDate((OrderDateTo ?? DateTime.Today).AddDays(1).AddSeconds(-1));

            var requestBody = new PostingFbsListRequest
            {
                Filter = new PostingFbsListFilter
                {
                    Since = since,
                    To = to,
                    Status = statuses.Count == 0 ? null : statuses
                },
                Limit = limit,
                Offset = _orderOffset,
                With = new PostingFbsListWith
                {
                    AnalyticsData = true,
                    FinancialData = true
                }
            };

            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/posting/fbs/list");
            message.Headers.Add("Client-Id", _currentAccount.SellerId);
            message.Headers.Add("Api-Key", _currentAccount.ApiKey);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var statusLine = $"请求失败: {(int)response.StatusCode} {response.ReasonPhrase}";
                OrderStatusMessage = statusLine;
                App.LogAppError($"Ozon API {statusLine} | {responseText}");
                MessageBox.Show(this, responseText, "Ozon API 错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var newItems = ParseOrderItems(responseText)
                .OrderByDescending(item => item.SortDateUtc)
                .ToList();

            var allItems = append
                ? OrderItems.Concat(newItems).OrderByDescending(item => item.SortDateUtc).ToList()
                : newItems;

            OrderItems.Clear();
            foreach (var item in allItems)
            {
                OrderItems.Add(item);
            }

            _orderOffset += limit;
            OnPropertyChanged(nameof(OrderOffsetDisplay));
            OrderStatusMessage = $"已加载 {OrderItems.Count}";

            await LoadOrderPicturesAsync(newItems);
        }
        catch (Exception ex)
        {
            OrderStatusMessage = "加载失败";
            App.LogAppError($"加载订单异常: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "加载失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isLoadingOrders = false;
            OnPropertyChanged(nameof(CanLoadOrders));
            OnPropertyChanged(nameof(CanLoadMoreOrders));
        }
    }

    private async Task LoadProductPricesAsync(List<ProductListItemDto> items)
    {
        var productIds = items
            .Where(i => i.ProductId.HasValue)
            .Select(i => i.ProductId!.Value.ToString())
            .Distinct()
            .ToList();

        if (productIds.Count == 0)
        {
            return;
        }

        var requestBody = new ProductPricesRequest
        {
            Filter = new ProductPricesFilter
            {
                ProductId = productIds
            },
            Limit = productIds.Count
        };

        try
        {
            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v5/product/info/prices");
            message.Headers.Add("Client-Id", _currentAccount!.SellerId);
            message.Headers.Add("Api-Key", _currentAccount.ApiKey);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                App.LogAppError($"Ozon API 浠锋牸璇锋眰澶辫触: {(int)response.StatusCode} {response.ReasonPhrase} | {responseText}");
                return;
            }

            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;
            JsonElement itemsElement;
            if (!TryGetProperty(root, "items", out itemsElement))
            {
                if (TryGetProperty(root, "result", out var result) && TryGetProperty(result, "items", out itemsElement))
                {
                    // found under result
                }
                else
                {
                    return;
                }
            }

            var priceMap = new Dictionary<string, (string price, string oldPrice)>();
            foreach (var item in itemsElement.EnumerateArray())
            {
                var productId = GetString(item, "product_id");
                if (string.IsNullOrWhiteSpace(productId))
                {
                    continue;
                }

                var priceValue = GetNestedString(item, "price", "price");
                var oldPriceValue = GetNestedString(item, "price", "old_price")
                    ?? GetNestedString(item, "price", "retail_price");
                var currency = GetNestedString(item, "price", "currency_code");

                var priceDisplay = FormatPrice(priceValue, currency);
                var oldPriceDisplay = FormatPrice(oldPriceValue, currency);

                priceMap[productId] = (priceDisplay, oldPriceDisplay);
            }

            foreach (var item in ProductItems)
            {
                if (priceMap.TryGetValue(item.ProductId, out var prices))
                {
                    item.PriceDisplay = prices.price;
                    item.OldPriceDisplay = prices.oldPrice;
                }
            }
        }
        catch (Exception ex)
        {
            App.LogAppError($"鍔犺浇浠锋牸澶辫触: {ex.GetType().Name} {ex.Message}");
        }
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (!TryGetProperty(element, property, out var value))
        {
            return null;
        }

        return GetJsonElementAsString(value);
    }

    private static string? GetJsonElementAsString(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static string? GetNestedString(JsonElement element, string level1, string level2)
    {
        if (!TryGetProperty(element, level1, out var child))
        {
            return null;
        }

        return GetString(child, level2);
    }

    private static string FormatPrice(string? value, string? currency)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "-";
        }

        if (string.IsNullOrWhiteSpace(currency))
        {
            return value;
        }

        return $"{value} {currency}";
    }

    private static DateTime ParseDateUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DateTime.MinValue;
        }

        if (DateTime.TryParse(value, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var date))
        {
            return date;
        }

        return DateTime.MinValue;
    }

    private static string FormatDisplayDate(DateTime dateUtc, string? fallback)
    {
        if (dateUtc == DateTime.MinValue)
        {
            return string.IsNullOrWhiteSpace(fallback) ? "-" : fallback;
        }

        var local = dateUtc.ToLocalTime();
        return local.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private static string FormatUtcDate(DateTime date)
        => date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    private static List<OrderListItem> ParseOrderItems(string responseText)
    {
        var results = new List<OrderListItem>();
        using var doc = JsonDocument.Parse(responseText);
        var root = doc.RootElement;
        JsonElement postingsElement;
        if (!TryGetProperty(root, "postings", out postingsElement))
        {
            if (TryGetProperty(root, "result", out var result) && TryGetProperty(result, "postings", out postingsElement))
            {
                // found under result
            }
            else
            {
                return results;
            }
        }

        foreach (var posting in postingsElement.EnumerateArray())
        {
            var postingNumber = GetString(posting, "posting_number") ?? "-";
            var status = GetString(posting, "status") ?? "-";
            var orderId = GetString(posting, "order_id") ?? "-";
            var receivedDateValue = GetString(posting, "in_process_at") ?? GetString(posting, "shipment_date") ?? "-";
            var sortDate = ParseDateUtc(receivedDateValue);
            var receivedDateDisplay = FormatDisplayDate(sortDate, receivedDateValue);

            var productsSummary = "-";
            var offerIds = new List<string>();
            var productIds = new List<string>();
            var itemsCount = 0;
            if (TryGetProperty(posting, "products", out var products) && products.ValueKind == JsonValueKind.Array)
            {
                itemsCount = products.GetArrayLength();
                var parts = new List<string>();
                foreach (var product in products.EnumerateArray())
                {
                    var offerId = GetString(product, "offer_id");
                    var productId = GetString(product, "product_id");
                    var name = GetString(product, "name") ?? offerId ?? "item";
                    var qty = GetString(product, "quantity") ?? "1";
                    parts.Add($"{name} x{qty}");
                    if (!string.IsNullOrWhiteSpace(offerId))
                    {
                        offerIds.Add(offerId);
                    }
                    if (!string.IsNullOrWhiteSpace(productId))
                    {
                        productIds.Add(productId);
                    }
                    if (parts.Count >= 3)
                    {
                        break;
                    }
                }

                productsSummary = parts.Count == 0 ? "-" : string.Join(", ", parts);
            }

            var totalPrice = GetNestedString(posting, "financial_data", "total_price")
                ?? GetNestedString(posting, "analytics_data", "total_price");

            var (bg, fg, text) = MapOrderStatus(status);
            results.Add(new OrderListItem
            {
                PostingNumber = postingNumber,
                StatusText = text,
                StatusBackground = bg,
                StatusForeground = fg,
                OrderIdDisplay = $"订单号: {orderId}",
                ShipmentDateDisplay = $"接收时间: {receivedDateDisplay}",
                ProductsSummary = productsSummary,
                OfferIdSummary = offerIds.Count == 0 ? "Offer ID: -" : $"Offer ID: {string.Join(", ", offerIds.Distinct().Take(6))}",
                OfferIdCopyValue = offerIds.Count == 0 ? string.Empty : string.Join(", ", offerIds.Distinct()),
                ItemsCountDisplay = $"商品数: {itemsCount}",
                TotalPriceDisplay = string.IsNullOrWhiteSpace(totalPrice) ? "-" : totalPrice,
                ProductIds = productIds.Distinct().ToList(),
                OfferIds = offerIds.Distinct().ToList(),
                SortDateUtc = sortDate
            });
        }

        return results;
    }

    private static (string bg, string fg, string text) MapOrderStatus(string status)
    {
        return status switch
        {
            "awaiting_packaging" => ("#E8F6EE", "#22A35A", "待打包"),
            "awaiting_deliver" => ("#E3F2FD", "#1E88E5", "待发货"),
            "delivering" => ("#FFF4E5", "#B26A00", "配送中"),
            "delivered" => ("#EEF7EE", "#1C7C3D", "已送达"),
            "cancelled" => ("#FCE8E6", "#B3261E", "已取消"),
            _ => ("#F3F4F6", "#6B7280", status)
        };
    }

    private async Task LoadOrderPicturesAsync(List<OrderListItem> items)
    {
        var productIds = items
            .SelectMany(i => i.ProductIds)
            .Distinct()
            .ToList();

        if (productIds.Count == 0)
        {
            var offerIds = items.SelectMany(i => i.OfferIds).Distinct().ToList();
            if (offerIds.Count == 0)
            {
                return;
            }

            var resolved = await ResolveProductIdsByOfferIdAsync(offerIds);
            foreach (var item in items)
            {
                if (item.ProductIds.Count == 0 && item.OfferIds.Count > 0)
                {
                    var mapped = item.OfferIds
                        .Select(id => resolved.TryGetValue(id, out var pid) ? pid : null)
                        .Where(pid => !string.IsNullOrWhiteSpace(pid))
                        .Distinct()
                        .ToList();
                    item.ProductIds.AddRange(mapped!);
                }
            }

            productIds = items.SelectMany(i => i.ProductIds).Distinct().ToList();
            if (productIds.Count == 0)
            {
                return;
            }
        }

        var requestBody = new ProductPicturesRequest
        {
            ProductId = productIds
        };

        try
        {
            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v2/product/pictures/info");
            message.Headers.Add("Client-Id", _currentAccount!.SellerId);
            message.Headers.Add("Api-Key", _currentAccount.ApiKey);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                App.LogAppError($"Ozon API 订单图片请求失败: {(int)response.StatusCode} {response.ReasonPhrase} | {responseText}");
                return;
            }

            var data = JsonSerializer.Deserialize<ProductPicturesResponse>(responseText, JsonOptions);
            var map = data?.Items?
                .Where(i => i.ProductId.HasValue && i.PrimaryPhoto is { Count: > 0 })
                .ToDictionary(i => i.ProductId!.Value.ToString(), i => i.PrimaryPhoto![0])
                ?? new Dictionary<string, string>();

            var tasks = new List<Task>();
            foreach (var item in items)
            {
                var photoUrl = item.ProductIds.Select(id => map.TryGetValue(id, out var url) ? url : null)
                    .FirstOrDefault(url => !string.IsNullOrWhiteSpace(url));
                if (string.IsNullOrWhiteSpace(photoUrl))
                {
                    continue;
                }

                tasks.Add(LoadAndBindOrderImageAsync(item, photoUrl));
            }

            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            App.LogAppError($"加载订单主图失败: {ex.GetType().Name} {ex.Message}");
        }
    }

    private async Task LoadAndBindOrderImageAsync(OrderListItem item, string url)
    {
        var productId = item.ProductIds.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(productId))
        {
            return;
        }

        var path = await GetOrDownloadImageAsync(productId, url);
        if (!string.IsNullOrWhiteSpace(path))
        {
            item.PrimaryPhotoPath = path;
        }
    }

    private async Task<Dictionary<string, string>> ResolveProductIdsByOfferIdAsync(List<string> offerIds)
    {
        var map = new Dictionary<string, string>();
        if (_currentAccount is null || offerIds.Count == 0)
        {
            return map;
        }

        try
        {
            var requestBody = new ProductListRequest
            {
                Filter = new ProductListFilter
                {
                    OfferId = offerIds,
                    Visibility = "ALL"
                },
                LastId = string.Empty,
                Limit = Math.Min(offerIds.Count, 1000)
            };

            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/list");
            message.Headers.Add("Client-Id", _currentAccount.SellerId);
            message.Headers.Add("Api-Key", _currentAccount.ApiKey);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseText = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                App.LogAppError($"Ozon API 订单图片解析失败: {(int)response.StatusCode} {response.ReasonPhrase} | {responseText}");
                return map;
            }

            var data = JsonSerializer.Deserialize<ProductListResponse>(responseText, JsonOptions);
            var items = data?.Result?.Items ?? new List<ProductListItemDto>();
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.OfferId) || !item.ProductId.HasValue)
                {
                    continue;
                }

                map[item.OfferId] = item.ProductId.Value.ToString();
            }
        }
        catch (Exception ex)
        {
            App.LogAppError($"订单图片解析异常: {ex.GetType().Name} {ex.Message}");
        }

        return map;
    }

    private async Task LoadAndBindImageAsync(ProductListItem item, string url)
    {
        var path = await GetOrDownloadImageAsync(item.ProductId, url);
        if (!string.IsNullOrWhiteSpace(path))
        {
            item.PrimaryPhotoPath = path;
        }
    }

    private async Task<string?> GetOrDownloadImageAsync(string productId, string url)
    {
        if (string.IsNullOrWhiteSpace(productId) || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var extension = ".jpg";
        try
        {
            var uri = new Uri(url);
            var ext = Path.GetExtension(uri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(ext) && ext.Length <= 5)
            {
                extension = ext;
            }
        }
        catch
        {
            // Ignore invalid url extension parsing.
        }

        var fileName = $"{productId}{extension}";
        var path = Path.Combine(_imageCacheDir, fileName);
        if (File.Exists(path))
        {
            return path;
        }

        await _imageDownloadSemaphore.WaitAsync();
        try
        {
            if (File.Exists(path))
            {
                return path;
            }

            var bytes = await _httpClient.GetByteArrayAsync(url);
            await File.WriteAllBytesAsync(path, bytes);
            return path;
        }
        catch (Exception ex)
        {
            App.LogAppError($"涓嬭浇涓诲浘澶辫触 {productId}: {ex.GetType().Name} {ex.Message}");
            return null;
        }
        finally
        {
            _imageDownloadSemaphore.Release();
        }
    }

    private async void LoadLastPage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentAccount is null)
        {
            MessageBox.Show(this, "请先在设置中添加并选择当前账号。", "未设置账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(ProductLimitText, out var limit) || limit <= 0)
        {
            MessageBox.Show(this, "Limit 请输入大于 0 的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_productTotal.HasValue || _productTotal.Value == 0)
        {
            MessageBox.Show(this, "请先加载列表以获取总数。", "无法跳转", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var offerIds = SplitIds(ProductOfferIdFilter);
        var productIds = SplitIds(ProductIdFilter);
        if (offerIds.Count > 0 || productIds.Count > 0)
        {
            MessageBox.Show(this, "筛选条件下无法计算末页。请清空筛选后再试。", "无法跳转", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _isLoadingProducts = true;
        OnPropertyChanged(nameof(CanLoadProducts));
        OnPropertyChanged(nameof(CanLoadMoreProducts));

        try
        {
            ProductItems.Clear();
            ProductLastIdDisplay = "-";
            ProductStatusMessage = "瀹氫綅鏈〉涓?..";

            var pages = (int)Math.Ceiling(_productTotal.Value / (double)limit);
            var lastId = string.Empty;
            for (var pageIndex = 0; pageIndex < pages; pageIndex++)
            {
                var requestBody = new ProductListRequest
                {
                    Filter = new ProductListFilter { Visibility = "ALL" },
                    LastId = lastId,
                    Limit = limit
                };

                var json = JsonSerializer.Serialize(requestBody, JsonOptions);
                using var message = new HttpRequestMessage(HttpMethod.Post, $"{OzonBaseUrl}/v3/product/list");
                message.Headers.Add("Client-Id", _currentAccount.SellerId);
                message.Headers.Add("Api-Key", _currentAccount.ApiKey);
                message.Content = new StringContent(json, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(message);
                var responseText = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    var statusLine = $"璇锋眰澶辫触: {(int)response.StatusCode} {response.ReasonPhrase}";
                    ProductStatusMessage = statusLine;
                    App.LogAppError($"Ozon API {statusLine} | {responseText}");
                    MessageBox.Show(this, responseText, "Ozon API 閿欒", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var data = JsonSerializer.Deserialize<ProductListResponse>(responseText, JsonOptions);
                var items = data?.Result?.Items ?? new List<ProductListItemDto>();
                lastId = data?.Result?.LastId ?? string.Empty;

                if (pageIndex == pages - 1)
                {
                    foreach (var item in items)
                    {
                        ProductItems.Add(ProductListItem.From(item));
                    }

                    ProductLastIdDisplay = data?.Result?.LastId ?? "-";
                    ProductStatusMessage = $"已加载末页 {ProductItems.Count} 条";
                    await LoadProductPicturesAsync(items);
                    await LoadProductPricesAsync(items);
                }

                if (items.Count == 0 || string.IsNullOrWhiteSpace(lastId))
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            ProductStatusMessage = "鍔犺浇澶辫触";
            App.LogAppError($"鏈〉鍔犺浇寮傚父: {ex.GetType().Name} {ex.Message}");
            MessageBox.Show(this, ex.Message, "鍔犺浇澶辫触", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isLoadingProducts = false;
            OnPropertyChanged(nameof(CanLoadProducts));
            OnPropertyChanged(nameof(CanLoadMoreProducts));
        }
    }
}

public sealed class AccountItem
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string SellerIdDisplay { get; init; } = string.Empty;
    public string ApiKeyDisplay { get; init; } = string.Empty;
    public bool IsCurrent { get; init; }

    public static AccountItem From(OzonAccount account)
    {
        var displayName = string.IsNullOrWhiteSpace(account.Name)
            ? $"Ozon {account.SellerId}"
            : account.Name!;

        return new AccountItem
        {
            Id = account.Id,
            DisplayName = displayName,
            SellerIdDisplay = $"Seller ID: {account.SellerId}",
            ApiKeyDisplay = $"API Key: {MaskApiKey(account.ApiKey)}",
            IsCurrent = account.IsCurrent
        };
    }

    private static string MaskApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return "****";
        }

        var trimmed = apiKey.Trim();
        if (trimmed.Length <= 2)
        {
            return "****";
        }

        if (trimmed.Length <= 6)
        {
            return $"{trimmed[..2]}****";
        }

        if (trimmed.Length <= 8)
        {
            return $"{trimmed[..2]}****{trimmed[^2..]}";
        }

        return $"{trimmed[..4]}****{trimmed[^4..]}";
    }
}

public sealed class ProductListItem : INotifyPropertyChanged
{
    private string _priceDisplay = "-";
    private string _oldPriceDisplay = "-";
    private string? _primaryPhotoPath;

    public string OfferId { get; init; } = string.Empty;
    public string ProductId { get; init; } = string.Empty;
    public string Archived { get; init; } = "-";
    public string HasFboStocks { get; init; } = "-";
    public string HasFbsStocks { get; init; } = "-";
    public string IsDiscounted { get; init; } = "-";
    public string QuantSummary { get; init; } = "-";
    public string StockTotal { get; init; } = "-";
    public string StatusText { get; init; } = "销售中";
    public string StatusBackground { get; init; } = "#E8F6EE";
    public string StatusForeground { get; init; } = "#22A35A";

    public string PriceDisplay
    {
        get => _priceDisplay;
        set
        {
            if (value == _priceDisplay)
            {
                return;
            }

            _priceDisplay = value;
            OnPropertyChanged();
        }
    }

    public string OldPriceDisplay
    {
        get => _oldPriceDisplay;
        set
        {
            if (value == _oldPriceDisplay)
            {
                return;
            }

            _oldPriceDisplay = value;
            OnPropertyChanged();
        }
    }

    public string? PrimaryPhotoPath
    {
        get => _primaryPhotoPath;
        set
        {
            if (value == _primaryPhotoPath)
            {
                return;
            }

            _primaryPhotoPath = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static ProductListItem From(ProductListItemDto dto)
    {
        var quantSummary = dto.Quants is null || dto.Quants.Count == 0
            ? "-"
            : string.Join(", ", dto.Quants.Select(q => $"{q.QuantCode}:{q.Quantity}"));

        var stockTotal = dto.Quants is null || dto.Quants.Count == 0
            ? "-"
            : dto.Quants.Sum(q => q.Quantity ?? 0).ToString();

        return new ProductListItem
        {
            OfferId = dto.OfferId ?? string.Empty,
            ProductId = dto.ProductId?.ToString() ?? string.Empty,
            Archived = dto.Archived.HasValue ? (dto.Archived.Value ? "是" : "否") : "-",
            HasFboStocks = dto.HasFboStocks.HasValue ? (dto.HasFboStocks.Value ? "有" : "无") : "-",
            HasFbsStocks = dto.HasFbsStocks.HasValue ? (dto.HasFbsStocks.Value ? "有" : "无") : "-",
            IsDiscounted = dto.IsDiscounted.HasValue ? (dto.IsDiscounted.Value ? "是" : "否") : "-",
            QuantSummary = quantSummary,
            StockTotal = stockTotal,
            StatusText = dto.Archived == true ? "已归档" : "销售中",
            StatusBackground = dto.Archived == true ? "#F3F4F6" : "#E8F6EE",
            StatusForeground = dto.Archived == true ? "#6B7280" : "#22A35A",
            PriceDisplay = "-",
            OldPriceDisplay = "-"
        };
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class OrderListItem : INotifyPropertyChanged
{
    private string? _primaryPhotoPath;

    public string PostingNumber { get; init; } = "-";
    public string StatusText { get; init; } = "-";
    public string StatusBackground { get; init; } = "#F3F4F6";
    public string StatusForeground { get; init; } = "#6B7280";
    public string OrderIdDisplay { get; init; } = "-";
    public string ShipmentDateDisplay { get; init; } = "-";
    public string ProductsSummary { get; init; } = "-";
    public string OfferIdSummary { get; init; } = "-";
    public string OfferIdCopyValue { get; init; } = string.Empty;
    public string ItemsCountDisplay { get; init; } = "-";
    public string TotalPriceDisplay { get; init; } = "-";
    public List<string> ProductIds { get; init; } = new();
    public List<string> OfferIds { get; init; } = new();

    public string? PrimaryPhotoPath
    {
        get => _primaryPhotoPath;
        set
        {
            if (value == _primaryPhotoPath)
            {
                return;
            }

            _primaryPhotoPath = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PrimaryPhotoPath)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DateTime SortDateUtc { get; init; } = DateTime.MinValue;
}

public sealed class WebCollectItem
{
    public string Title { get; init; } = "-";
    public string Url { get; init; } = "-";
    public string TimeDisplay { get; init; } = "-";
}

public sealed class DraftListItem : INotifyPropertyChanged
{
    private const string DefaultModelNameValue = "model_001";
    private bool _isEditing;
    private string _editablePayloadJson = string.Empty;
    private bool _isUpdatingAttributesJson;

    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = "-";
    public string Url { get; init; } = "-";
    public string Status { get; init; } = "draft";
    public string TimeDisplay { get; init; } = "-";
    public string OfferId { get; init; } = "-";
    public string CategoryId { get; init; } = "-";
    public string TypeId { get; init; } = "-";
    public string PriceDisplay { get; init; } = "-";
    public string Vat { get; init; } = "-";
    public string DimensionsDisplay { get; init; } = "-";
    public string WeightDisplay { get; init; } = "-";
    public string Barcode { get; init; } = "-";
    public int ImageCount { get; init; }
    public int AttributeCount { get; init; }
    public int MissingCount { get; init; }
    public string MissingFieldsDisplay { get; init; } = "-";
    public string ReadinessText { get; init; } = "待补全";
    public string ReadinessForeground { get; init; } = "#B45309";
    public string PrimaryImageUrl { get; init; } = string.Empty;
    public string TitleZh { get; init; } = "-";
    public string TagsZhDisplay { get; init; } = "-";
    public string DescriptionZh { get; init; } = "-";
    public string TitleRu { get; init; } = "-";
    public string TagsRuDisplay { get; init; } = "-";
    public string DescriptionRu { get; init; } = "-";
    public string RawTitle { get; init; } = "-";
    public string RawPrice { get; init; } = "-";
    public string AttributesRawDisplay { get; init; } = "-";
    public string DetailPointsDisplay { get; init; } = "-";
    public string ImagesSelectedDisplay { get; init; } = "-";
    public string OzonItemJsonDisplay { get; init; } = "{}";
    public string PayloadJson { get; init; } = "{}";
    public string PublishTaskId { get; init; } = "-";
    public string PublishStateDisplay { get; init; } = "-";
    public string PublishCheckedAt { get; init; } = "-";
    public string PublishErrorSummary { get; init; } = "-";
    public string EditName { get; set; } = string.Empty;
    public string EditDescription { get; set; } = string.Empty;
    public string EditOfferId { get; set; } = string.Empty;
    public string EditPrice { get; set; } = string.Empty;
    public string EditCurrencyCode { get; set; } = string.Empty;
    public string EditVat { get; set; } = string.Empty;
    public string EditCategoryId { get; set; } = string.Empty;
    public string EditTypeId { get; set; } = string.Empty;
    public string EditDepth { get; set; } = string.Empty;
    public string EditWidth { get; set; } = string.Empty;
    public string EditHeight { get; set; } = string.Empty;
    public string EditDimensionUnit { get; set; } = string.Empty;
    public string EditWeight { get; set; } = string.Empty;
    public string EditWeightUnit { get; set; } = string.Empty;
    public string EditBarcode { get; set; } = string.Empty;
    public string EditImagesText { get; set; } = string.Empty;
    public string EditTagsRu { get; set; } = string.Empty;
    public string EditModelName { get; set; } = string.Empty;
    public string EditAttributesJson { get; set; } = "[]";
    public ObservableCollection<DraftAttributeEditRow> AttributeRows { get; } = new();

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (value == _isEditing)
            {
                return;
            }

            _isEditing = value;
            OnPropertyChanged();
        }
    }

    public string EditablePayloadJson
    {
        get => _editablePayloadJson;
        set
        {
            if (value == _editablePayloadJson)
            {
                return;
            }

            _editablePayloadJson = value;
            OnPropertyChanged();
        }
    }

    public void BeginEdit()
    {
        if (string.IsNullOrWhiteSpace(EditOfferId))
        {
            EditOfferId = BuildDefaultOfferId(Id);
        }
        if (string.IsNullOrWhiteSpace(EditCategoryId)) EditCategoryId = "00001";
        EditDepth = NormalizePositiveNumber(EditDepth, "20");
        EditWidth = NormalizePositiveNumber(EditWidth, "20");
        EditHeight = NormalizePositiveNumber(EditHeight, "20");
        if (string.IsNullOrWhiteSpace(EditTypeId)) EditTypeId = "10000001";
        EditDimensionUnit = "cm";
        EditWeight = NormalizePositiveNumber(EditWeight, "100");
        EditWeightUnit = "g";
        if (string.IsNullOrWhiteSpace(EditCurrencyCode)) EditCurrencyCode = "CNY";
        if (string.IsNullOrWhiteSpace(EditVat)) EditVat = "0";
        if (TitleRu != "-") EditName = TitleRu;
        if (DescriptionRu != "-") EditDescription = DescriptionRu;
        if (string.IsNullOrWhiteSpace(EditModelName)) EditModelName = DefaultModelNameValue;

        EditablePayloadJson = PayloadJson;
        IsEditing = true;
        OnPropertyChanged(nameof(EditName));
        OnPropertyChanged(nameof(EditDescription));
        OnPropertyChanged(nameof(EditOfferId));
        OnPropertyChanged(nameof(EditPrice));
        OnPropertyChanged(nameof(EditCurrencyCode));
        OnPropertyChanged(nameof(EditVat));
        OnPropertyChanged(nameof(EditCategoryId));
        OnPropertyChanged(nameof(EditTypeId));
        OnPropertyChanged(nameof(EditDepth));
        OnPropertyChanged(nameof(EditWidth));
        OnPropertyChanged(nameof(EditHeight));
        OnPropertyChanged(nameof(EditDimensionUnit));
        OnPropertyChanged(nameof(EditWeight));
        OnPropertyChanged(nameof(EditWeightUnit));
        OnPropertyChanged(nameof(EditBarcode));
        OnPropertyChanged(nameof(EditImagesText));
        OnPropertyChanged(nameof(EditTagsRu));
        OnPropertyChanged(nameof(EditModelName));
        OnPropertyChanged(nameof(EditAttributesJson));
    }

    public void CancelEdit()
    {
        IsEditing = false;
        EditablePayloadJson = PayloadJson;
        LoadEditFieldsFromPayload();
    }

    public void SetAttributeTemplate(IEnumerable<DraftCategoryAttributeDefinition> definitions)
    {
        AttributeRows.Clear();
        foreach (var definition in definitions)
        {
            var displayName = definition.Name;
            if (!string.IsNullOrWhiteSpace(definition.EnglishName) &&
                !string.Equals(definition.EnglishName, definition.Name, StringComparison.OrdinalIgnoreCase))
            {
                displayName = $"{definition.Name} / {definition.EnglishName}";
            }

            var row = new DraftAttributeEditRow
            {
                ParentDraftId = Id,
                AttributeId = definition.Id,
                Name = displayName,
                IsRequired = definition.IsRequired,
                ValueText = string.Empty
            };
            AttachAttributeRow(row);
            AttributeRows.Add(row);
        }

        if (!AttributeRows.Any(r => IsModelNameAttribute(r.Name)))
        {
            var row = new DraftAttributeEditRow
            {
                ParentDraftId = Id,
                AttributeId = string.Empty,
                Name = "model_name",
                ValueText = DefaultModelNameValue,
                IsRequired = false
            };
            AttachAttributeRow(row);
            AttributeRows.Add(row);
        }

        SyncAttributesJsonFromRows();
    }

    public void AddEmptyAttributeRow()
    {
        var row = new DraftAttributeEditRow
        {
            ParentDraftId = Id,
            AttributeId = string.Empty,
            Name = string.Empty,
            ValueText = string.Empty,
            IsRequired = false
        };
        AttachAttributeRow(row);
        AttributeRows.Add(row);
        SyncAttributesJsonFromRows();
    }

    public void RemoveAttributeRow(DraftAttributeEditRow row)
    {
        if (!AttributeRows.Remove(row))
        {
            return;
        }

        SyncAttributesJsonFromRows();
    }

    public void SetTypeIdFromCategory(string typeId)
    {
        EditTypeId = typeId;
        OnPropertyChanged(nameof(EditTypeId));
    }

    public void ApplyCategorySelection(string categoryId, string? typeId)
    {
        EditCategoryId = categoryId;
        OnPropertyChanged(nameof(EditCategoryId));
        if (!string.IsNullOrWhiteSpace(typeId))
        {
            EditTypeId = typeId!;
            OnPropertyChanged(nameof(EditTypeId));
        }
    }

    public void ClearCategorySelection()
    {
        EditCategoryId = string.Empty;
        EditTypeId = string.Empty;
        OnPropertyChanged(nameof(EditCategoryId));
        OnPropertyChanged(nameof(EditTypeId));
    }

    public bool TryBuildUpdatedPayload(out string payloadJson, out string? errorMessage)
    {
        payloadJson = string.Empty;
        errorMessage = null;

        try
        {
            var root = JsonNode.Parse(PayloadJson) as JsonObject ?? new JsonObject();
            var ozonItem = root["ozon_item"] as JsonObject ?? new JsonObject();
            var defaultOfferId = string.IsNullOrWhiteSpace(EditOfferId) ? BuildDefaultOfferId(Id) : EditOfferId.Trim();
            var defaultName = string.IsNullOrWhiteSpace(EditName)
                ? (TitleRu != "-" ? TitleRu : (TitleZh != "-" ? TitleZh : RawTitle))
                : EditName.Trim();
            var defaultDescription = string.IsNullOrWhiteSpace(EditDescription)
                ? (DescriptionRu != "-" ? DescriptionRu : DescriptionZh)
                : EditDescription.Trim();
            var defaultCurrencyCode = string.IsNullOrWhiteSpace(EditCurrencyCode) ? "CNY" : EditCurrencyCode.Trim();
            var defaultVat = string.IsNullOrWhiteSpace(EditVat) ? "0" : EditVat.Trim();
            var defaultDepth = NormalizePositiveNumber(EditDepth, "20");
            var defaultWidth = NormalizePositiveNumber(EditWidth, "20");
            var defaultHeight = NormalizePositiveNumber(EditHeight, "20");
            var defaultDimensionUnit = "cm";
            var defaultWeight = NormalizePositiveNumber(EditWeight, "100");
            var defaultWeightUnit = "g";
            if (!TryParsePositiveLongNode(EditCategoryId, out var categoryNode))
            {
                errorMessage = "description_category_id 无效：请从官方类目树选择类目（必须是正整数ID）。";
                return false;
            }

            if (!TryParsePositiveLongNode(EditTypeId, out var typeNode))
            {
                errorMessage = "type_id 无效：请从类目自动带出或填写正确的正整数ID。";
                return false;
            }

            var imageUrls = ParseImageLines(EditImagesText);
            var primaryImage = imageUrls.FirstOrDefault() ?? string.Empty;
            var defaultBarcode = string.IsNullOrWhiteSpace(EditBarcode) ? string.Empty : EditBarcode.Trim();

            ozonItem["offer_id"] = defaultOfferId;
            ozonItem["name"] = defaultName;
            ozonItem["description"] = defaultDescription;
            ozonItem["price"] = string.IsNullOrWhiteSpace(EditPrice) ? string.Empty : EditPrice.Trim();
            ozonItem["currency_code"] = defaultCurrencyCode;
            ozonItem["vat"] = defaultVat;
            ozonItem["description_category_id"] = categoryNode;
            ozonItem["type_id"] = typeNode;
            ozonItem["depth"] = ParseDoubleOrZero(defaultDepth);
            ozonItem["width"] = ParseDoubleOrZero(defaultWidth);
            ozonItem["height"] = ParseDoubleOrZero(defaultHeight);
            ozonItem["dimension_unit"] = defaultDimensionUnit;
            ozonItem["weight"] = ParseDoubleOrZero(defaultWeight);
            ozonItem["weight_unit"] = defaultWeightUnit;
            if (string.IsNullOrWhiteSpace(defaultBarcode))
            {
                ozonItem.Remove("barcode");
            }
            else
            {
                ozonItem["barcode"] = defaultBarcode;
            }
            ozonItem["primary_image"] = primaryImage;

            var imagesArray = new JsonArray();
            foreach (var image in imageUrls)
            {
                imagesArray.Add(image);
            }

            ozonItem["images"] = imagesArray;

            SyncAttributesJsonFromRows();
            var attrNode = JsonNode.Parse(EditAttributesJson ?? "[]");
            if (attrNode is not JsonArray attrArray)
            {
                errorMessage = "属性数据格式无效。";
                return false;
            }

            var modelName = string.IsNullOrWhiteSpace(EditModelName) ? DefaultModelNameValue : EditModelName.Trim();
            EnsureModelNameAttribute(attrArray, modelName);
            ozonItem["attributes"] = attrArray;

            root["ozon_item"] = ozonItem;
            root["primary_image"] = primaryImage;
            var selectedImagesArray = new JsonArray();
            foreach (var imageUrl in imageUrls)
            {
                selectedImagesArray.Add(new JsonObject { ["url"] = imageUrl });
            }

            root["images_selected"] = selectedImagesArray;

            var missingFields = ComputeMissingRequiredFields(ozonItem, imageUrls.Count);
            var missingArray = new JsonArray();
            foreach (var field in missingFields)
            {
                missingArray.Add(field);
            }

            root["ozon_required_missing"] = missingArray;
            root["title_ru"] = defaultName;
            root["description_ru"] = defaultDescription;
            var tagsRuArray = new JsonArray();
            foreach (var tag in ParseTagsText(EditTagsRu))
            {
                tagsRuArray.Add(tag);
            }

            root["tags_ru"] = tagsRuArray;

            payloadJson = root.ToJsonString();
            EditablePayloadJson = root.ToJsonString(PrettyJsonOptions);
            return true;
        }
        catch (JsonException ex)
        {
            errorMessage = $"JSON 格式错误：{ex.Message}";
            return false;
        }
    }

    public static DraftListItem From(DraftItem item)
    {
        var title = "-";
        var url = "-";
        var offerId = "-";
        var categoryId = "-";
        var typeId = "-";
        var priceDisplay = "-";
        var vat = "-";
        var dimensionsDisplay = "-";
        var weightDisplay = "-";
        var barcode = "-";
        var imageCount = 0;
        var attributeCount = 0;
        var missingFields = new List<string>();
        var primaryImageUrl = string.Empty;
        var titleZh = "-";
        var tagsZh = "-";
        var descriptionZh = "-";
        var titleRu = "-";
        var tagsRu = "-";
        var descriptionRu = "-";
        var rawTitle = "-";
        var rawPrice = "-";
        var attributesRaw = "-";
        var detailPoints = "-";
        var imagesSelected = "-";
        var ozonItemJsonDisplay = "{}";
        var payloadJsonDisplay = item.PayloadJson;
        var editName = string.Empty;
        var editDescription = string.Empty;
        var editOfferId = string.Empty;
        var editPrice = string.Empty;
        var editCurrencyCode = string.Empty;
        var editVat = string.Empty;
        var editCategoryId = string.Empty;
        var editTypeId = string.Empty;
        var editDepth = string.Empty;
        var editWidth = string.Empty;
        var editHeight = string.Empty;
        var editDimensionUnit = string.Empty;
        var editWeight = string.Empty;
        var editWeightUnit = string.Empty;
        var editBarcode = string.Empty;
        var editImagesText = string.Empty;
        var editTagsRu = string.Empty;
        var editAttributesJson = "[]";
        var editModelName = string.Empty;
        var publishTaskId = "-";
        var publishStateDisplay = "-";
        var publishCheckedAt = "-";
        var publishErrorSummary = "-";

        try
        {
            using var doc = JsonDocument.Parse(item.PayloadJson);
            var root = doc.RootElement;
            payloadJsonDisplay = JsonSerializer.Serialize(root, PrettyJsonOptions);

            titleZh = GetString(root, "title_zh") ?? "-";
            tagsZh = JoinArrayAsLines(root, "tags_zh");
            descriptionZh = GetString(root, "description_zh") ?? "-";
            titleRu = GetString(root, "title_ru") ?? "-";
            tagsRu = JoinArrayAsLines(root, "tags_ru");
            descriptionRu = GetString(root, "description_ru") ?? "-";
            editTagsRu = tagsRu == "-" ? string.Empty : tagsRu.Replace(Environment.NewLine, ", ");
            rawTitle = GetString(root, "title_raw") ?? GetString(root, "title") ?? "-";
            rawPrice = GetString(root, "price_raw") ?? "-";
            attributesRaw = JoinArrayAsLines(root, "attributes_raw");
            detailPoints = JoinArrayAsLines(root, "detail_points_raw");
            imagesSelected = JoinImageUrlsAsLines(root, "images_selected");

            title = titleRu != "-" ? titleRu : (titleZh != "-" ? titleZh : rawTitle);
            url = GetString(root, "page_url")
                  ?? GetString(root, "url")
                  ?? GetString(root, "pageUrl")
                  ?? "-";
            if (url == "-" && TryGetProperty(root, "raw_1688", out var raw1688) && raw1688.ValueKind == JsonValueKind.Object)
            {
                url = GetString(raw1688, "pageUrl")
                      ?? GetString(raw1688, "page_url")
                      ?? "-";
            }

            if (TryGetProperty(root, "primary_image", out var rootPrimaryImage))
            {
                primaryImageUrl = GetJsonElementAsString(rootPrimaryImage) ?? string.Empty;
            }

            if (TryGetProperty(root, "ozon_item", out var ozonItem) && ozonItem.ValueKind == JsonValueKind.Object)
            {
                ozonItemJsonDisplay = JsonSerializer.Serialize(ozonItem, PrettyJsonOptions);
                offerId = GetString(ozonItem, "offer_id") ?? "-";
                categoryId = GetString(ozonItem, "description_category_id") ?? "-";
                typeId = GetString(ozonItem, "type_id") ?? "-";
                vat = GetString(ozonItem, "vat") ?? "-";
                barcode = GetString(ozonItem, "barcode") ?? "-";
                editName = GetString(ozonItem, "name") ?? string.Empty;
                editDescription = GetString(ozonItem, "description") ?? string.Empty;
                editOfferId = offerId == "-" ? string.Empty : offerId;
                editPrice = GetString(ozonItem, "price") ?? string.Empty;
                editCurrencyCode = GetString(ozonItem, "currency_code") ?? string.Empty;
                editVat = vat == "-" ? string.Empty : vat;
                editCategoryId = categoryId == "-" ? string.Empty : categoryId;
                editTypeId = typeId == "-" ? string.Empty : typeId;
                editDepth = GetString(ozonItem, "depth") ?? string.Empty;
                editWidth = GetString(ozonItem, "width") ?? string.Empty;
                editHeight = GetString(ozonItem, "height") ?? string.Empty;
                editDimensionUnit = GetString(ozonItem, "dimension_unit") ?? string.Empty;
                editWeight = GetString(ozonItem, "weight") ?? string.Empty;
                editWeightUnit = GetString(ozonItem, "weight_unit") ?? string.Empty;
                editBarcode = barcode == "-" ? string.Empty : barcode;

                var price = GetString(ozonItem, "price");
                var currencyCode = GetString(ozonItem, "currency_code");
                if (!string.IsNullOrWhiteSpace(price) || !string.IsNullOrWhiteSpace(currencyCode))
                {
                    priceDisplay = $"{price ?? "-"} {currencyCode ?? string.Empty}".Trim();
                }

                var depth = GetDouble(ozonItem, "depth");
                var width = GetDouble(ozonItem, "width");
                var height = GetDouble(ozonItem, "height");
                var dimensionUnit = GetString(ozonItem, "dimension_unit");
                if (depth > 0 && width > 0 && height > 0 && !string.IsNullOrWhiteSpace(dimensionUnit))
                {
                    dimensionsDisplay = $"{depth:g}x{width:g}x{height:g} {dimensionUnit}";
                }

                var weight = GetDouble(ozonItem, "weight");
                var weightUnit = GetString(ozonItem, "weight_unit");
                if (weight > 0 && !string.IsNullOrWhiteSpace(weightUnit))
                {
                    weightDisplay = $"{weight:g} {weightUnit}";
                }

                imageCount = GetArrayCount(ozonItem, "images");
                attributeCount = GetArrayCount(ozonItem, "attributes");
                editImagesText = JoinArrayAsLines(ozonItem, "images");

                if (string.IsNullOrWhiteSpace(primaryImageUrl) && TryGetProperty(ozonItem, "primary_image", out var ozonPrimaryImage))
                {
                    primaryImageUrl = GetJsonElementAsString(ozonPrimaryImage) ?? string.Empty;
                }

                if (TryGetProperty(ozonItem, "attributes", out var attributesElement) && attributesElement.ValueKind == JsonValueKind.Array)
                {
                    editAttributesJson = JsonSerializer.Serialize(attributesElement, PrettyJsonOptions);
                    editModelName = ExtractModelNameFromAttributes(attributesElement);
                }
            }

            if (string.IsNullOrWhiteSpace(primaryImageUrl) && TryGetProperty(root, "images_selected", out var selectedImages) && selectedImages.ValueKind == JsonValueKind.Array)
            {
                foreach (var image in selectedImages.EnumerateArray())
                {
                    var imageUrl = GetString(image, "url");
                    if (!string.IsNullOrWhiteSpace(imageUrl))
                    {
                        primaryImageUrl = imageUrl;
                        break;
                    }
                }
            }

            if (TryGetProperty(root, "ozon_required_missing", out var missingElement) && missingElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in missingElement.EnumerateArray())
                {
                    var field = GetJsonElementAsString(element);
                    if (!string.IsNullOrWhiteSpace(field))
                    {
                        missingFields.Add(field);
                    }
                }
            }

            if (TryGetProperty(root, "ozon_publish", out var publishElement) && publishElement.ValueKind == JsonValueKind.Object)
            {
                publishTaskId = GetString(publishElement, "task_id") ?? "-";
                publishStateDisplay = GetString(publishElement, "state") ?? "-";
                publishCheckedAt = GetString(publishElement, "last_check_at") ?? GetString(publishElement, "requested_at") ?? "-";
                if (TryGetProperty(publishElement, "errors", out var errorsElement) && errorsElement.ValueKind == JsonValueKind.Array)
                {
                    var errs = new List<string>();
                    foreach (var e in errorsElement.EnumerateArray())
                    {
                        var text = GetJsonElementAsString(e);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            errs.Add(text);
                        }
                    }

                    publishErrorSummary = errs.Count == 0 ? "-" : string.Join("; ", errs);
                }
            }
        }
        catch
        {
            // ignore parse errors
        }

        var missingCount = missingFields.Count;
        var missingFieldsDisplay = missingCount == 0 ? "-" : string.Join(", ", missingFields);

        var draft = new DraftListItem
        {
            Id = item.Id,
            Title = title,
            Url = url,
            Status = string.IsNullOrWhiteSpace(item.Status) ? "draft" : item.Status,
            TimeDisplay = item.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            OfferId = offerId,
            CategoryId = categoryId,
            TypeId = typeId,
            PriceDisplay = priceDisplay,
            Vat = vat,
            DimensionsDisplay = dimensionsDisplay,
            WeightDisplay = weightDisplay,
            Barcode = barcode,
            ImageCount = imageCount,
            AttributeCount = attributeCount,
            MissingCount = missingCount,
            MissingFieldsDisplay = missingFieldsDisplay,
            ReadinessText = missingCount == 0 ? "可上架" : "待补全",
            ReadinessForeground = missingCount == 0 ? "#2F7D32" : "#B45309",
            PrimaryImageUrl = primaryImageUrl,
            TitleZh = titleZh,
            TagsZhDisplay = tagsZh,
            DescriptionZh = descriptionZh,
            TitleRu = titleRu,
            TagsRuDisplay = tagsRu,
            DescriptionRu = descriptionRu,
            RawTitle = rawTitle,
            RawPrice = rawPrice,
            AttributesRawDisplay = attributesRaw,
            DetailPointsDisplay = detailPoints,
            ImagesSelectedDisplay = imagesSelected,
            OzonItemJsonDisplay = ozonItemJsonDisplay,
            PayloadJson = payloadJsonDisplay,
            PublishTaskId = publishTaskId,
            PublishStateDisplay = publishStateDisplay,
            PublishCheckedAt = FormatPublishTime(publishCheckedAt),
            PublishErrorSummary = publishErrorSummary,
            EditablePayloadJson = payloadJsonDisplay,
            EditName = string.IsNullOrWhiteSpace(editName) ? (titleRu != "-" ? titleRu : (titleZh != "-" ? titleZh : rawTitle)) : editName,
            EditDescription = string.IsNullOrWhiteSpace(editDescription) ? (descriptionRu != "-" ? descriptionRu : descriptionZh) : editDescription,
            EditOfferId = string.IsNullOrWhiteSpace(editOfferId) ? BuildDefaultOfferId(item.Id) : editOfferId,
            EditPrice = editPrice,
            EditCurrencyCode = string.IsNullOrWhiteSpace(editCurrencyCode) ? "CNY" : editCurrencyCode,
            EditVat = string.IsNullOrWhiteSpace(editVat) ? "0" : editVat,
            EditCategoryId = string.IsNullOrWhiteSpace(editCategoryId) ? "00001" : editCategoryId,
            EditTypeId = string.IsNullOrWhiteSpace(editTypeId) ? "10000001" : editTypeId,
            EditDepth = NormalizePositiveNumber(editDepth, "20"),
            EditWidth = NormalizePositiveNumber(editWidth, "20"),
            EditHeight = NormalizePositiveNumber(editHeight, "20"),
            EditDimensionUnit = "cm",
            EditWeight = NormalizePositiveNumber(editWeight, "100"),
            EditWeightUnit = "g",
            EditBarcode = editBarcode,
            EditImagesText = string.IsNullOrWhiteSpace(editImagesText) ? ImagesDisplayToEditable(imagesSelected) : editImagesText,
            EditTagsRu = editTagsRu,
            EditModelName = string.IsNullOrWhiteSpace(editModelName) ? DefaultModelNameValue : editModelName,
            EditAttributesJson = editAttributesJson
        };

        draft.LoadAttributeRowsFromJson(draft.EditAttributesJson);
        return draft;
    }

    private void LoadEditFieldsFromPayload()
    {
        try
        {
            using var doc = JsonDocument.Parse(PayloadJson);
            var root = doc.RootElement;
            var tagsText = JoinArrayAsLines(root, "tags_ru");
            EditTagsRu = tagsText == "-" ? string.Empty : tagsText.Replace(Environment.NewLine, ", ");
            if (TryGetProperty(root, "ozon_item", out var ozonItem) && ozonItem.ValueKind == JsonValueKind.Object)
            {
                EditName = GetString(ozonItem, "name") ?? EditName;
                EditDescription = GetString(ozonItem, "description") ?? EditDescription;
                EditOfferId = GetString(ozonItem, "offer_id") ?? EditOfferId;
                EditPrice = GetString(ozonItem, "price") ?? EditPrice;
                EditCurrencyCode = GetString(ozonItem, "currency_code") ?? (string.IsNullOrWhiteSpace(EditCurrencyCode) ? "CNY" : EditCurrencyCode);
                EditVat = GetString(ozonItem, "vat") ?? (string.IsNullOrWhiteSpace(EditVat) ? "0" : EditVat);
                EditCategoryId = GetString(ozonItem, "description_category_id") ?? (string.IsNullOrWhiteSpace(EditCategoryId) ? "00001" : EditCategoryId);
                EditTypeId = GetString(ozonItem, "type_id") ?? (string.IsNullOrWhiteSpace(EditTypeId) ? "10000001" : EditTypeId);
                EditDepth = NormalizePositiveNumber(GetString(ozonItem, "depth") ?? EditDepth, "20");
                EditWidth = NormalizePositiveNumber(GetString(ozonItem, "width") ?? EditWidth, "20");
                EditHeight = NormalizePositiveNumber(GetString(ozonItem, "height") ?? EditHeight, "20");
                EditDimensionUnit = "cm";
                EditWeight = NormalizePositiveNumber(GetString(ozonItem, "weight") ?? EditWeight, "100");
                EditWeightUnit = "g";
                EditBarcode = GetString(ozonItem, "barcode") ?? EditBarcode;
                EditImagesText = JoinArrayAsLines(ozonItem, "images");
                if (TryGetProperty(ozonItem, "attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Array)
                {
                    EditAttributesJson = JsonSerializer.Serialize(attrs, PrettyJsonOptions);
                    var detectedModelName = ExtractModelNameFromAttributes(attrs);
                    if (!string.IsNullOrWhiteSpace(detectedModelName))
                    {
                        EditModelName = detectedModelName;
                    }
                    LoadAttributeRowsFromJson(EditAttributesJson);
                }
            }
            if (string.IsNullOrWhiteSpace(EditModelName)) EditModelName = DefaultModelNameValue;
        }
        catch
        {
            // keep existing edit fields
        }
    }

    private static string BuildDefaultOfferId(string draftId)
    {
        var seed = Math.Abs((draftId ?? string.Empty).GetHashCode());
        var suffix = (seed % 10000);
        return $"1{suffix:0000}";
    }

    private static string ImagesDisplayToEditable(string imagesSelectedDisplay)
        => imagesSelectedDisplay == "-" ? string.Empty : imagesSelectedDisplay;

    private static string FormatPublishTime(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "-")
        {
            return "-";
        }

        if (DateTimeOffset.TryParse(raw, out var dt))
        {
            return dt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
        }

        return raw;
    }

    private static List<string> ParseImageLines(string text)
    {
        return text
            .Split(new[] { '\r', '\n', ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static List<string> ParseTagsText(string? tagsText)
    {
        if (string.IsNullOrWhiteSpace(tagsText))
        {
            return new List<string>();
        }

        return tagsText
            .Split(new[] { ',', '，', ';', '；', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static void EnsureModelNameAttribute(JsonArray attributes, string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return;
        }

        JsonObject? target = null;
        foreach (var node in attributes)
        {
            if (node is not JsonObject attr)
            {
                continue;
            }

            var attrName = attr["name"]?.ToString() ?? string.Empty;
            if (IsModelNameAttribute(attrName))
            {
                target = attr;
                break;
            }
        }

        if (target is null)
        {
            target = new JsonObject
            {
                ["name"] = "model_name"
            };
            attributes.Add(target);
        }

        target["values"] = new JsonArray
        {
            new JsonObject
            {
                ["value"] = modelName.Trim()
            }
        };
    }

    private static string ExtractModelNameFromAttributes(JsonElement attributesElement)
    {
        if (attributesElement.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        foreach (var attr in attributesElement.EnumerateArray())
        {
            var name = GetString(attr, "name") ?? string.Empty;
            if (!IsModelNameAttribute(name))
            {
                continue;
            }

            var value = ExtractAttributeValueText(attr);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private static bool IsModelNameAttribute(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("Название модели", StringComparison.OrdinalIgnoreCase)
            || name.Contains("model_name", StringComparison.OrdinalIgnoreCase)
            || name.Contains("model name", StringComparison.OrdinalIgnoreCase);
    }

    private static JsonNode? ParseLongOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return long.TryParse(value.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n)
            ? JsonValue.Create(n)
            : null;
    }

    private static bool TryParsePositiveLongNode(string? value, out JsonNode? node)
    {
        node = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!long.TryParse(value.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n) || n <= 0)
        {
            return false;
        }

        node = JsonValue.Create(n);
        return true;
    }

    private static double ParseDoubleOrZero(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        return double.TryParse(value.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private static string NormalizePositiveNumber(string? value, string defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        var trimmed = value.Trim();
        if (!double.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) || n <= 0)
        {
            return defaultValue;
        }

        return trimmed;
    }

    private static long ParseLongSafe(string value)
        => long.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static List<string> ComputeMissingRequiredFields(JsonObject ozonItem, int imageCount)
    {
        var missing = new List<string>();

        var offerId = ozonItem["offer_id"]?.ToString();
        if (string.IsNullOrWhiteSpace(offerId))
        {
            missing.Add("offer_id");
        }

        var name = ozonItem["name"]?.ToString();
        if (string.IsNullOrWhiteSpace(name))
        {
            missing.Add("name");
        }

        var price = ozonItem["price"]?.ToString();
        if (string.IsNullOrWhiteSpace(price))
        {
            missing.Add("price");
        }

        var currency = ozonItem["currency_code"]?.ToString();
        if (string.IsNullOrWhiteSpace(currency))
        {
            missing.Add("currency_code");
        }

        var vat = ozonItem["vat"]?.ToString();
        if (string.IsNullOrWhiteSpace(vat))
        {
            missing.Add("vat");
        }

        if (ozonItem["description_category_id"] is null)
        {
            missing.Add("description_category_id");
        }

        if (ozonItem["type_id"] is null)
        {
            missing.Add("type_id");
        }

        if (imageCount <= 0)
        {
            missing.Add("images");
            missing.Add("primary_image");
        }

        var depth = ParseDoubleOrZero(ozonItem["depth"]?.ToString());
        var width = ParseDoubleOrZero(ozonItem["width"]?.ToString());
        var height = ParseDoubleOrZero(ozonItem["height"]?.ToString());
        var dimensionUnit = ozonItem["dimension_unit"]?.ToString();
        if (depth <= 0 || width <= 0 || height <= 0 || string.IsNullOrWhiteSpace(dimensionUnit))
        {
            missing.Add("dimensions");
        }

        var weight = ParseDoubleOrZero(ozonItem["weight"]?.ToString());
        var weightUnit = ozonItem["weight_unit"]?.ToString();
        if (weight <= 0 || string.IsNullOrWhiteSpace(weightUnit))
        {
            missing.Add("weight");
        }

        return missing;
    }

    private void LoadAttributeRowsFromJson(string? attributesJson)
    {
        AttributeRows.Clear();
        if (string.IsNullOrWhiteSpace(attributesJson))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(attributesJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var attr in doc.RootElement.EnumerateArray())
            {
                var id = GetString(attr, "id") ?? string.Empty;
                var name = GetString(attr, "name") ?? string.Empty;
                var required = GetBool(attr, "required") || GetBool(attr, "is_required");
                var valueText = ExtractAttributeValueText(attr);
                var row = new DraftAttributeEditRow
                {
                    ParentDraftId = Id,
                    AttributeId = id,
                    Name = name,
                    IsRequired = required,
                    ValueText = valueText
                };
                AttachAttributeRow(row);
                AttributeRows.Add(row);
            }
        }
        catch
        {
            // ignore parse errors
        }
    }

    private void AttachAttributeRow(DraftAttributeEditRow row)
    {
        row.PropertyChanged += (_, _) =>
        {
            if (_isUpdatingAttributesJson)
            {
                return;
            }

            SyncAttributesJsonFromRows();
        };
    }

    private void SyncAttributesJsonFromRows()
    {
        _isUpdatingAttributesJson = true;
        try
        {
            var array = new JsonArray();
            foreach (var row in AttributeRows)
            {
                if (string.IsNullOrWhiteSpace(row.AttributeId) && string.IsNullOrWhiteSpace(row.Name) && string.IsNullOrWhiteSpace(row.ValueText))
                {
                    continue;
                }

                var valueItems = new JsonArray();
                foreach (var value in SplitAttributeValues(row.ValueText))
                {
                    valueItems.Add(new JsonObject { ["value"] = value });
                }

                var obj = new JsonObject
                {
                    ["id"] = ParseLongSafe(row.AttributeId),
                    ["name"] = string.IsNullOrWhiteSpace(row.Name) ? null : row.Name.Trim(),
                    ["required"] = row.IsRequired,
                    ["values"] = valueItems
                };
                array.Add(obj);
            }

            EditAttributesJson = array.ToJsonString(PrettyJsonOptions);
            OnPropertyChanged(nameof(EditAttributesJson));
        }
        finally
        {
            _isUpdatingAttributesJson = false;
        }
    }

    private static string ExtractAttributeValueText(JsonElement attributeElement)
    {
        if (!TryGetProperty(attributeElement, "values", out var valuesElement) || valuesElement.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var values = new List<string>();
        foreach (var item in valuesElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                var value = GetString(item, "value") ?? GetString(item, "dictionary_value") ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    values.Add(value);
                }
                continue;
            }

            var raw = GetJsonElementAsString(item);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                values.Add(raw);
            }
        }

        return string.Join(", ", values);
    }

    private static List<string> SplitAttributeValues(string? valueText)
    {
        if (string.IsNullOrWhiteSpace(valueText))
        {
            return new List<string>();
        }

        return valueText
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string JoinArrayAsLines(JsonElement element, string property)
    {
        if (!TryGetProperty(element, property, out var arrayElement) || arrayElement.ValueKind != JsonValueKind.Array)
        {
            return "-";
        }

        var values = new List<string>();
        foreach (var item in arrayElement.EnumerateArray())
        {
            var value = GetJsonElementAsString(item);
            if (!string.IsNullOrWhiteSpace(value))
            {
                values.Add(value);
            }
        }

        return values.Count == 0 ? "-" : string.Join(Environment.NewLine, values);
    }

    private static string JoinImageUrlsAsLines(JsonElement element, string property)
    {
        if (!TryGetProperty(element, property, out var arrayElement) || arrayElement.ValueKind != JsonValueKind.Array)
        {
            return "-";
        }

        var values = new List<string>();
        foreach (var item in arrayElement.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.Object ? GetString(item, "url") : GetJsonElementAsString(item);
            if (!string.IsNullOrWhiteSpace(value))
            {
                values.Add(value);
            }
        }

        return values.Count == 0 ? "-" : string.Join(Environment.NewLine, values);
    }

    private static bool TryGetProperty(JsonElement element, string property, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return element.TryGetProperty(property, out value);
    }

    private static int GetArrayCount(JsonElement element, string property)
    {
        if (!TryGetProperty(element, property, out var arrayElement) || arrayElement.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        return arrayElement.GetArrayLength();
    }

    private static double GetDouble(JsonElement element, string property)
    {
        if (!TryGetProperty(element, property, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDouble(out var n) ? n : 0,
            JsonValueKind.String => double.TryParse(value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n)
                ? n
                : 0,
            _ => 0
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
            JsonValueKind.String => bool.TryParse(value.GetString(), out var b) && b,
            _ => false
        };
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return GetJsonElementAsString(value);
    }

    private static string? GetJsonElementAsString(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true
    };

public event PropertyChangedEventHandler? PropertyChanged;

private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class DraftCategoryTreeCacheModel
{
    public string ResponseJson { get; set; } = string.Empty;
    public Dictionary<string, string> NameZhMap { get; set; } = new(StringComparer.Ordinal);
    public DateTimeOffset SavedAt { get; set; }
}

public sealed class DraftCategoryOptionItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string NameZh { get; init; } = string.Empty;
    public string TypeId { get; init; } = string.Empty;
    public string DisplayPath { get; init; } = string.Empty;
    public string DisplayText { get; init; } = string.Empty;
}

public sealed class DraftCategoryNode : INotifyPropertyChanged
{
    private string _displayName = string.Empty;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (value == _displayName)
            {
                return;
            }

            _displayName = value;
            OnPropertyChanged();
        }
    }

    public string TypeId { get; init; } = string.Empty;
    public ObservableCollection<DraftCategoryNode> Children { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class DraftCategoryAttributeDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string EnglishName { get; init; } = string.Empty;
    public bool IsRequired { get; init; }
    public bool IsCollection { get; init; }
    public string? DictionaryId { get; init; }
}

public sealed class DraftAttributeEditRow : INotifyPropertyChanged
{
    private string _parentDraftId = string.Empty;
    private string _attributeId = string.Empty;
    private string _name = string.Empty;
    private string _valueText = string.Empty;
    private bool _isRequired;

    public string ParentDraftId
    {
        get => _parentDraftId;
        set
        {
            if (value == _parentDraftId)
            {
                return;
            }

            _parentDraftId = value;
            OnPropertyChanged();
        }
    }

    public string AttributeId
    {
        get => _attributeId;
        set
        {
            if (value == _attributeId)
            {
                return;
            }

            _attributeId = value;
            OnPropertyChanged();
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (value == _name)
            {
                return;
            }

            _name = value;
            OnPropertyChanged();
        }
    }

    public string ValueText
    {
        get => _valueText;
        set
        {
            if (value == _valueText)
            {
                return;
            }

            _valueText = value;
            OnPropertyChanged();
        }
    }

    public bool IsRequired
    {
        get => _isRequired;
        set
        {
            if (value == _isRequired)
            {
                return;
            }

            _isRequired = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class PostingFbsListRequest
{
    [JsonPropertyName("filter")]
    public PostingFbsListFilter? Filter { get; set; }

    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    [JsonPropertyName("with")]
    public PostingFbsListWith? With { get; set; }
}

public sealed class PostingFbsListFilter
{
    [JsonPropertyName("since")]
    public string? Since { get; set; }

    [JsonPropertyName("to")]
    public string? To { get; set; }

    [JsonPropertyName("status")]
    public List<string>? Status { get; set; }
}

public sealed class PostingFbsListWith
{
    [JsonPropertyName("analytics_data")]
    public bool AnalyticsData { get; set; }

    [JsonPropertyName("financial_data")]
    public bool FinancialData { get; set; }
}
public sealed class ProductListRequest
{
    [JsonPropertyName("filter")]
    public ProductListFilter? Filter { get; set; }

    [JsonPropertyName("last_id")]
    public string? LastId { get; set; }

    [JsonPropertyName("limit")]
    public int Limit { get; set; }
}

public sealed class ProductListFilter
{
    [JsonPropertyName("offer_id")]
    public List<string>? OfferId { get; set; }

    [JsonPropertyName("product_id")]
    public List<string>? ProductId { get; set; }

    [JsonPropertyName("visibility")]
    public string? Visibility { get; set; }
}

public sealed class ProductListResponse
{
    [JsonPropertyName("result")]
    public ProductListResult? Result { get; set; }
}

public sealed class ProductListResult
{
    [JsonPropertyName("items")]
    public List<ProductListItemDto>? Items { get; set; }

    [JsonPropertyName("last_id")]
    public string? LastId { get; set; }

    [JsonPropertyName("total")]
    public int? Total { get; set; }
}

public sealed class ProductListItemDto
{
    [JsonPropertyName("archived")]
    public bool? Archived { get; set; }

    [JsonPropertyName("has_fbo_stocks")]
    public bool? HasFboStocks { get; set; }

    [JsonPropertyName("has_fbs_stocks")]
    public bool? HasFbsStocks { get; set; }

    [JsonPropertyName("is_discounted")]
    public bool? IsDiscounted { get; set; }

    [JsonPropertyName("offer_id")]
    public string? OfferId { get; set; }

    [JsonPropertyName("product_id")]
    public long? ProductId { get; set; }

    [JsonPropertyName("quants")]
    public List<ProductQuantDto>? Quants { get; set; }
}

public sealed class ProductQuantDto
{
    [JsonPropertyName("quant_code")]
    public string? QuantCode { get; set; }

    [JsonPropertyName("quantity")]
    public int? Quantity { get; set; }
}

public sealed class ProductPicturesRequest
{
    [JsonPropertyName("product_id")]
    public List<string> ProductId { get; set; } = new();
}

public sealed class ProductPicturesResponse
{
    [JsonPropertyName("items")]
    public List<ProductPictureItem>? Items { get; set; }
}

public sealed class ProductPictureItem
{
    [JsonPropertyName("product_id")]
    public long? ProductId { get; set; }

    [JsonPropertyName("primary_photo")]
    public List<string>? PrimaryPhoto { get; set; }
}

public sealed class ProductPricesRequest
{
    [JsonPropertyName("filter")]
    public ProductPricesFilter? Filter { get; set; }

    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    [JsonPropertyName("cursor")]
    public string? Cursor { get; set; }
}

public sealed class ProductPricesFilter
{
    [JsonPropertyName("product_id")]
    public List<string>? ProductId { get; set; }
}
