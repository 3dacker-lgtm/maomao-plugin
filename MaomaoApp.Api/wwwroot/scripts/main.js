const state = {
  accounts: [],
  currentAccount: null,
  orders: [],
  orderOffset: 0,
  products: [],
  productLastId: "-",
  productTotal: "-",
  drafts: [],
  selectedDraft: null,
  categoryTree: null,
  categoryExpanded: {},
  categoryPanelOpen: false,
  translationCache: {},
  translationPending: {},
  translationQueue: [],
  translationTimer: null,
  previewTranslationPending: {},
  previewTranslationQueue: [],
  previewTranslationTimer: null,
  previewTranslationFailed: {},
  previewTranslationNoModel: false,
  translationModelRuntime: null,
  modelProviders: [],
  currentModelProviderId: '',
  imageModelProviders: [],
  currentImageModelProviderId: '',
  settingsLoaded: {
    model: false,
    data: false
  }
};

const el = (id) => document.getElementById(id);
const viewEls = Array.from(document.querySelectorAll('.view'));
const navEls = Array.from(document.querySelectorAll('.nav-item'));
const quickEls = Array.from(document.querySelectorAll('[data-jump]'));
const settingsTabs = Array.from(document.querySelectorAll('.settings-tab'));
const settingsSections = Array.from(document.querySelectorAll('.settings-section'));
const availableViews = new Set(viewEls.map((section) => section.dataset.view));
let categoryCatalogPollTimer = null;
let localZhBackfillPollTimer = null;
let activeAttrOptionRow = null;
let activeDefaultScopeMenu = null;
let categoryCatalogRunning = false;
let localZhBackfillRunning = false;

function setActiveView(view) {
  const resolvedView = availableViews.has(view) ? view : 'drafts';
  viewEls.forEach((section) => {
    section.classList.toggle('is-active', section.dataset.view === resolvedView);
  });
  navEls.forEach((btn) => {
    btn.classList.toggle('is-active', btn.dataset.view === resolvedView || (resolvedView === 'draft-edit' && btn.dataset.view === 'drafts'));
  });
  const hashView = resolvedView === 'draft-edit' ? 'drafts' : resolvedView;
  if (window.location.hash !== `#${hashView}`) {
    history.replaceState(null, '', `#${hashView}`);
  }
  if (resolvedView === 'settings') {
    ensureSettingsDataLoaded(getActiveSettingsTab()).catch((err) => {
      setStatus('modelStatus', `设置加载失败: ${err.message}`);
      setStatus('catalogWarehouseSyncStatus', `设置加载失败: ${err.message}`);
    });
  }
}

function isViewActive(view) {
  const section = document.querySelector(`.view[data-view="${view}"]`);
  return !!section && section.classList.contains('is-active');
}

function setActiveSettings(tab) {
  settingsTabs.forEach((btn) => {
    btn.classList.toggle('is-active', btn.dataset.settings === tab);
  });
  settingsSections.forEach((section) => {
    section.classList.toggle('is-active', section.dataset.settings === tab);
  });
  if (isViewActive('settings')) {
    ensureSettingsDataLoaded(tab).catch((err) => {
      setStatus('modelStatus', `设置加载失败: ${err.message}`);
      setStatus('catalogWarehouseSyncStatus', `设置加载失败: ${err.message}`);
    });
  }
}

function getActiveSettingsTab() {
  return document.querySelector('.settings-tab.is-active')?.dataset.settings || 'accounts';
}

async function ensureSettingsDataLoaded(tab, force = false) {
  if (tab === 'model') {
    if (state.settingsLoaded.model && !force) return;
    await loadModelSettings();
    state.settingsLoaded.model = true;
    return;
  }
  if (tab === 'data') {
    if (state.settingsLoaded.data && !force) return;
    await Promise.all([loadCategoryCatalogInitStatus(), loadLocalZhBackfillStatus()]);
    state.settingsLoaded.data = true;
  }
}

async function apiRequest(path, options = {}) {
  const config = {
    method: options.method || 'GET',
    headers: {
      'Content-Type': 'application/json'
    }
  };
  if (options.body !== undefined) {
    config.body = JSON.stringify(options.body);
  }

  let response;
  try {
    response = await fetch(path, config);
  } catch {
    throw new Error(`network_error: 无法连接服务端，请确认程序已启动并可访问 ${window.location.origin}`);
  }
  const text = await response.text();
  let data = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = text;
  }

  if (!response.ok) {
    const message = data && data.error ? data.error : response.statusText;
    throw new Error(message || 'request_failed');
  }
  return data;
}

function normalizeItems(data) {
  if (!data) return [];
  if (Array.isArray(data)) return data;
  if (Array.isArray(data.items)) return data.items;
  if (Array.isArray(data.result)) return data.result;
  if (Array.isArray(data.data)) return data.data;
  if (data.result && Array.isArray(data.result.items)) return data.result.items;
  return [];
}

function pick(obj, keys, fallback = '-') {
  if (!obj) return fallback;
  for (const key of keys) {
    if (obj[key] !== undefined && obj[key] !== null && obj[key] !== '') {
      return obj[key];
    }
  }
  return fallback;
}

function formatDate(value) {
  if (!value) return '-';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return String(value);
  return date.toLocaleString('zh-CN');
}

function setStatus(id, message) {
  const node = el(id);
  if (node) node.textContent = message;
}

function extractTextsDeep(input, out = []) {
  if (input === null || input === undefined) return out;
  if (typeof input === 'string') {
    const text = input.trim();
    if (text) out.push(text);
    return out;
  }
  if (Array.isArray(input)) {
    input.forEach((item) => extractTextsDeep(item, out));
    return out;
  }
  if (typeof input === 'object') {
    Object.values(input).forEach((value) => extractTextsDeep(value, out));
  }
  return out;
}

function formatPublishInfo(draft) {
  const payload = parsePayload(draft);
  const publish = payload?.ozon_publish || null;
  if (!publish || typeof publish !== 'object') {
    return { summary: '暂无上架记录', raw: '-' };
  }

  const stateText = publish.state || '-';
  const taskId = publish.task_id || '-';
  const requestedAt = formatDate(publish.requested_at);
  const checkedAt = formatDate(publish.last_check_at);
  const info = publish.info_response || null;
  const importResp = publish.import_response || null;

  const allTexts = extractTextsDeep([importResp, info]);
  const missingIds = Array.from(new Set(
    allTexts
      .flatMap((line) => Array.from(String(line).matchAll(/\b\d{4,}\b/g)).map((m) => m[0]))
      .filter(Boolean)
  ));

  const requiredHint = allTexts.find((line) => /必填|обязат|required/i.test(line)) || '';
  const lines = [
    `状态: ${stateText}`,
    `任务ID: ${taskId}`,
    `提交时间: ${requestedAt}`,
    `查询时间: ${checkedAt}`
  ];
  if (requiredHint) lines.push(`提示: ${requiredHint}`);
  if (missingIds.length) lines.push(`疑似缺失字段ID: ${missingIds.join(', ')}`);

  const raw = JSON.stringify(
    {
      state: publish.state || null,
      task_id: publish.task_id || null,
      import_response: importResp,
      info_response: info
    },
    null,
    2
  );
  return { summary: lines.join('\n'), raw: raw || '-' };
}

function renderDraftPublishInfo(draft) {
  const summaryEl = editorEl('draftPublishSummary');
  const rawEl = editorEl('draftPublishRaw');
  if (!summaryEl || !rawEl) return;
  const info = formatPublishInfo(draft);
  summaryEl.textContent = info.summary;
  rawEl.textContent = info.raw;
}

function renderList(containerId, items, renderer) {
  const container = el(containerId);
  if (!container) return;
  container.innerHTML = '';
  if (!items.length) {
    const empty = document.createElement('div');
    empty.className = 'list-card';
    empty.textContent = '暂无数据';
    container.appendChild(empty);
    return;
  }
  items.forEach((item) => container.appendChild(renderer(item)));
}

async function loadHealth() {
  try {
    const data = await apiRequest('/api/health');
    const time = formatDate(data?.serverTime || data?.server_time);
    el('overviewHealthTime').textContent = time;
    el('apiHealth').textContent = '正常';
  } catch (err) {
    el('overviewHealthTime').textContent = '-';
    el('apiHealth').textContent = '异常';
  }
}

async function loadCurrentAccount() {
  try {
    const data = await apiRequest('/api/accounts/current');
    state.currentAccount = data;
    el('currentAccountName').textContent = data?.name || data?.sellerId || '当前账号';
    el('currentAccountSeller').textContent = `Seller ID: ${data?.sellerId || '-'}`;
  } catch {
    state.currentAccount = null;
    el('currentAccountName').textContent = '未设置';
    el('currentAccountSeller').textContent = 'Seller ID: -';
  }
}

async function loadAccounts() {
  try {
    const data = await apiRequest('/api/accounts');
    state.accounts = normalizeItems(data) || [];
    el('overviewAccountsCount').textContent = state.accounts.length.toString();
    renderAccounts();
  } catch (err) {
    console.error(err);
  }
}

function renderAccounts() {
  renderList('accountList', state.accounts, (account) => {
    const card = document.createElement('div');
    card.className = 'list-card';

    const title = document.createElement('div');
    title.className = 'card-title';
    title.textContent = account.name || `Ozon ${account.sellerId}`;

    const sub = document.createElement('div');
    sub.className = 'card-sub';
    sub.textContent = `Seller ID: ${account.sellerId || '-'}`;

    const row = document.createElement('div');
    row.className = 'card-row';
    row.innerHTML = `<span>API Key: ${(account.apiKey || '').slice(0, 6)}***</span>`;

    const actions = document.createElement('div');
    actions.className = 'card-row';

    const current = document.createElement('span');
    current.className = 'badge';
    current.textContent = account.isCurrent ? '当前' : '非当前';

    const setBtn = document.createElement('button');
    setBtn.className = 'ghost';
    setBtn.textContent = '设为当前';
    setBtn.onclick = () => setCurrentAccount(account.id);

    const delBtn = document.createElement('button');
    delBtn.className = 'danger';
    delBtn.textContent = '删除账号';
    delBtn.onclick = () => deleteAccount(account.id);

    actions.append(current, setBtn, delBtn);
    card.append(title, sub, row, actions);
    return card;
  });
}

async function addAccount() {
  const name = el('accountName').value.trim();
  const sellerId = el('accountSellerId').value.trim();
  const apiKey = el('accountApiKey').value.trim();
  if (!sellerId || !apiKey) {
    alert('Seller ID 和 API Key 必填');
    return;
  }
  await apiRequest('/api/accounts', {
    method: 'POST',
    body: {
      name: name || null,
      sellerId,
      apiKey,
      setCurrent: state.accounts.length === 0
    }
  });
  el('accountName').value = '';
  el('accountSellerId').value = '';
  el('accountApiKey').value = '';
  await loadAccounts();
  await loadCurrentAccount();
}

async function deleteAccount(id) {
  if (!confirm('确认删除该账号？')) return;
  await apiRequest(`/api/accounts/${id}`, { method: 'DELETE' });
  await loadAccounts();
  await loadCurrentAccount();
}

async function setCurrentAccount(id) {
  await apiRequest(`/api/accounts/${id}/current`, { method: 'POST' });
  await loadAccounts();
  await loadCurrentAccount();
}

async function loadModelSettings() {
  try {
    const data = await apiRequest('/api/model/settings');
    state.modelProviders = normalizeModelProviders(data?.providers || []);
    state.currentModelProviderId = String(data?.currentProviderId || '').trim();
    state.imageModelProviders = normalizeModelProviders(data?.imageProviders || []);
    state.currentImageModelProviderId = String(data?.currentImageProviderId || '').trim();
    if (!state.modelProviders.length) {
      state.modelProviders = [{
        id: `src_${Date.now()}`,
        name: '默认来源',
        apiBase: data?.apiBase || '',
        apiKey: data?.apiKey || ''
      }];
      state.currentModelProviderId = state.modelProviders[0].id;
    }
    if (!state.imageModelProviders.length) {
      state.imageModelProviders = [{
        id: `img_src_${Date.now()}`,
        name: '生图默认来源',
        apiBase: data?.imageApiBase || data?.apiBase || '',
        apiKey: data?.imageApiKey || data?.apiKey || ''
      }];
      state.currentImageModelProviderId = state.imageModelProviders[0].id;
    }
    applyCurrentProviderToFields();
    applyCurrentImageProviderToFields();
    renderModelSourceList();
    renderImageModelSourceList();
    const savedModel = String(data?.model || '').trim();
    const savedImageModel = String(data?.imageModel || '').trim();
    if (savedModel) {
      const modelSelect = el('modelName');
      if (modelSelect) {
        const exists = Array.from(modelSelect.options || []).some((x) => x.value === savedModel);
        if (!exists) {
          const opt = document.createElement('option');
          opt.value = savedModel;
          opt.textContent = `${savedModel} (saved)`;
          modelSelect.appendChild(opt);
        }
        modelSelect.value = savedModel;
      }
      state.translationModelRuntime = {
        model: savedModel,
        apiBase: String(data?.apiBase || '').trim(),
        apiKey: String(data?.apiKey || '').trim(),
        loadedAt: Date.now()
      };
      state.previewTranslationNoModel = false;
    }
    if (savedImageModel) {
      const imageModelSelect = el('modelImageName');
      if (imageModelSelect) {
        const exists = Array.from(imageModelSelect.options || []).some((x) => x.value === savedImageModel);
        if (!exists) {
          const opt = document.createElement('option');
          opt.value = savedImageModel;
          opt.textContent = `${savedImageModel} (saved)`;
          imageModelSelect.appendChild(opt);
        }
        imageModelSelect.value = savedImageModel;
      }
    }
    setStatus('modelStatus', '已加载模型设置（未自动请求模型列表）');
  } catch {}
}

function normalizeModelProviders(list) {
  const seen = new Set();
  const out = [];
  (Array.isArray(list) ? list : [])
    .forEach((item, idx) => {
      const apiBase = String(item?.apiBase || '').trim();
      const apiKey = String(item?.apiKey || '').trim();
      if (!apiBase || !apiKey) return;
      const id = String(item?.id || `src_${idx}_${Date.now()}`).trim();
      if (!id || seen.has(id)) return;
      seen.add(id);
      out.push({
        id,
        name: String(item?.name || `来源 ${out.length + 1}`).trim(),
        apiBase,
        apiKey
      });
    });
  return out;
}

function getCurrentModelProvider() {
  return (state.modelProviders || []).find((x) => x.id === state.currentModelProviderId) || null;
}

function getCurrentImageModelProvider() {
  return (state.imageModelProviders || []).find((x) => x.id === state.currentImageModelProviderId) || null;
}

function applyCurrentProviderToFields() {
  const current = getCurrentModelProvider();
  el('modelApiBase').value = current?.apiBase || '';
  el('modelApiKey').value = current?.apiKey || '';
}

function applyCurrentImageProviderToFields() {
  const current = getCurrentImageModelProvider();
  el('modelImageApiBase').value = current?.apiBase || '';
  el('modelImageApiKey').value = current?.apiKey || '';
}

function renderModelSourceList() {
  const container = el('modelSourceList');
  if (!container) return;
  container.innerHTML = '';
  (state.modelProviders || []).forEach((source) => {
    const chip = document.createElement('div');
    chip.className = `chip ${state.currentModelProviderId === source.id ? 'is-active' : ''}`.trim();
    const label = document.createElement('span');
    label.textContent = source.name;
    const actions = document.createElement('span');
    actions.className = 'chip-actions';
    const useBtn = document.createElement('button');
    useBtn.type = 'button';
    useBtn.textContent = '使用';
    useBtn.onclick = () => {
      state.currentModelProviderId = source.id;
      applyCurrentProviderToFields();
      renderModelSourceList();
      loadModels().catch(() => {});
    };
    const delBtn = document.createElement('button');
    delBtn.type = 'button';
    delBtn.textContent = '删除';
    delBtn.onclick = () => {
      state.modelProviders = (state.modelProviders || []).filter((x) => x.id !== source.id);
      if (state.currentModelProviderId === source.id) {
        state.currentModelProviderId = state.modelProviders[0]?.id || '';
        applyCurrentProviderToFields();
        loadModels().catch(() => {});
      }
      renderModelSourceList();
    };
    actions.append(useBtn, delBtn);
    chip.append(label, actions);
    container.appendChild(chip);
  });
}

function renderImageModelSourceList() {
  const container = el('imageModelSourceList');
  if (!container) return;
  container.innerHTML = '';
  (state.imageModelProviders || []).forEach((source) => {
    const chip = document.createElement('div');
    chip.className = `chip ${state.currentImageModelProviderId === source.id ? 'is-active' : ''}`.trim();
    const label = document.createElement('span');
    label.textContent = source.name;
    const actions = document.createElement('span');
    actions.className = 'chip-actions';
    const useBtn = document.createElement('button');
    useBtn.type = 'button';
    useBtn.textContent = '使用';
    useBtn.onclick = () => {
      state.currentImageModelProviderId = source.id;
      applyCurrentImageProviderToFields();
      renderImageModelSourceList();
      loadImageModels().catch(() => {});
    };
    const delBtn = document.createElement('button');
    delBtn.type = 'button';
    delBtn.textContent = '删除';
    delBtn.onclick = () => {
      state.imageModelProviders = (state.imageModelProviders || []).filter((x) => x.id !== source.id);
      if (state.currentImageModelProviderId === source.id) {
        state.currentImageModelProviderId = state.imageModelProviders[0]?.id || '';
        applyCurrentImageProviderToFields();
        loadImageModels().catch(() => {});
      }
      renderImageModelSourceList();
    };
    actions.append(useBtn, delBtn);
    chip.append(label, actions);
    container.appendChild(chip);
  });
}

function addModelSource() {
  const name = String(el('modelSourceName')?.value || '').trim() || `来源 ${(state.modelProviders || []).length + 1}`;
  const apiBase = String(el('modelSourceApiBase')?.value || '').trim();
  const apiKey = String(el('modelSourceApiKey')?.value || '').trim();
  if (!apiBase || !apiKey) {
    alert('模型地址和 API Key 必填');
    return;
  }
  const id = `src_${Date.now()}_${Math.floor(Math.random() * 10000)}`;
  state.modelProviders = [...(state.modelProviders || []), { id, name, apiBase, apiKey }];
  state.currentModelProviderId = id;
  el('modelSourceName').value = '';
  el('modelSourceApiBase').value = '';
  el('modelSourceApiKey').value = '';
  applyCurrentProviderToFields();
  renderModelSourceList();
  loadModels().catch(() => {});
}

function addImageModelSource() {
  const name = String(el('imageModelSourceName')?.value || '').trim() || `生图来源 ${(state.imageModelProviders || []).length + 1}`;
  const apiBase = String(el('imageModelSourceApiBase')?.value || '').trim();
  const apiKey = String(el('imageModelSourceApiKey')?.value || '').trim();
  if (!apiBase || !apiKey) {
    alert('生图模型地址和 API Key 必填');
    return;
  }
  const id = `img_src_${Date.now()}_${Math.floor(Math.random() * 10000)}`;
  state.imageModelProviders = [...(state.imageModelProviders || []), { id, name, apiBase, apiKey }];
  state.currentImageModelProviderId = id;
  el('imageModelSourceName').value = '';
  el('imageModelSourceApiBase').value = '';
  el('imageModelSourceApiKey').value = '';
  applyCurrentImageProviderToFields();
  renderImageModelSourceList();
  loadImageModels().catch(() => {});
}

async function loadBlockedAttributeSettings() {
  try {
    const data = await apiRequest('/api/ozon/attributes/filter');
    const mapText = String(data?.defaultMapText || '').trim();
    const scopedMapText = String(data?.scopedDefaultMapText || '').trim();
    globalDefaultValueMap = parseDefaultValueMapText(mapText);
    const scopedFromDedicated = parseScopedDefaultValueMapText(scopedMapText);
    const scopedFromDefaultText = parseScopedDefaultValueMapText(mapText);
    scopedDefaultValueMap = new Map([...scopedFromDefaultText.entries(), ...scopedFromDedicated.entries()]);
    const total = globalDefaultValueMap.size + scopedDefaultValueMap.size;
    setStatus('defaultRuleStatus', total ? `已加载 ${total} 条` : '未配置规则');
  } catch {
    globalDefaultValueMap = new Map();
    scopedDefaultValueMap = new Map();
    setStatus('defaultRuleStatus', '加载默认规则失败');
  } finally {
    renderBlockedIdsUi();
  }
}

async function saveModelSettings() {
  const apiBase = el('modelApiBase').value.trim();
  const apiKey = el('modelApiKey').value.trim();
  const model = el('modelName').value.trim();
  const imageModel = el('modelImageName')?.value?.trim() || '';
  const imageApiBase = el('modelImageApiBase')?.value?.trim() || '';
  const imageApiKey = el('modelImageApiKey')?.value?.trim() || '';
  if (!state.modelProviders.length) {
    throw new Error('请至少配置一个模型来源');
  }
  if (!state.imageModelProviders.length) {
    throw new Error('请至少配置一个生图来源');
  }
  const current = getCurrentModelProvider();
  const currentImage = getCurrentImageModelProvider();
  if (current) {
    current.apiBase = apiBase || current.apiBase;
    current.apiKey = apiKey || current.apiKey;
  }
  if (currentImage) {
    currentImage.apiBase = imageApiBase || currentImage.apiBase;
    currentImage.apiKey = imageApiKey || currentImage.apiKey;
  }
  const data = await apiRequest('/api/model/settings', {
    method: 'PUT',
    body: {
      apiBase,
      apiKey,
      model,
      imageModel,
      providers: state.modelProviders || [],
      currentProviderId: state.currentModelProviderId || null,
      imageApiBase,
      imageApiKey,
      imageProviders: state.imageModelProviders || [],
      currentImageProviderId: state.currentImageModelProviderId || null
    }
  });
  setStatus('modelStatus', '模型设置已保存');
  state.modelProviders = normalizeModelProviders(data?.providers || state.modelProviders || []);
  state.currentModelProviderId = String(data?.currentProviderId || state.currentModelProviderId || '').trim();
  state.imageModelProviders = normalizeModelProviders(data?.imageProviders || state.imageModelProviders || []);
  state.currentImageModelProviderId = String(data?.currentImageProviderId || state.currentImageModelProviderId || '').trim();
  applyCurrentProviderToFields();
  applyCurrentImageProviderToFields();
  renderModelSourceList();
  renderImageModelSourceList();
  await loadModels(data?.model || model);
  await loadImageModels(data?.imageModel || imageModel);
}

async function saveBlockedAttributeSettings() {
  if (savingGlobalDefaultRules) return;
  savingGlobalDefaultRules = true;
  let total = 0;
  try {
    setStatus('defaultRuleStatus', '保存中...');
    await apiRequest('/api/ozon/attributes/filter', {
      method: 'PUT',
      body: {
        blockedIds: '',
        defaultValueIds: '',
        defaultMapText: buildCombinedDefaultRuleText(),
        scopedDefaultMapText: normalizeScopedDefaultValueMapText(scopedDefaultValueMap)
      }
    });
    const verified = await apiRequest('/api/ozon/attributes/filter');
    const verifiedMapText = String(verified?.defaultMapText || '');
    const verifiedScopedMapText = String(verified?.scopedDefaultMapText || '');
    globalDefaultValueMap = parseDefaultValueMapText(verifiedMapText);
    const scopedFromDedicated = parseScopedDefaultValueMapText(verifiedScopedMapText);
    const scopedFromDefaultText = parseScopedDefaultValueMapText(verifiedMapText);
    scopedDefaultValueMap = new Map([...scopedFromDefaultText.entries(), ...scopedFromDedicated.entries()]);
    total = globalDefaultValueMap.size + scopedDefaultValueMap.size;
  } finally {
    savingGlobalDefaultRules = false;
  }
  renderBlockedIdsUi();
  draftAutoAttributes = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(draftAutoAttributes, false));
  renderDraftAttributeFields(draftAttributeCatalog, draftAutoAttributes);
  syncAttributesTextareaFromFields();
  setStatus('draftStatus', `已保存默认规则 ${total} 条`);
  setStatus('modelStatus', `已保存默认规则 ${total} 条`);
  setStatus('defaultRuleStatus', `保存成功，共 ${total} 条`);
}

async function loadModels(preferredModel = '') {
  const apiBase = el('modelApiBase').value.trim();
  const apiKey = el('modelApiKey').value.trim();
  setStatus('modelStatus', '正在加载可用模型...');
  const query = (!apiBase || !apiKey)
    ? ''
    : `?apiBase=${encodeURIComponent(apiBase)}&apiKey=${encodeURIComponent(apiKey)}`;
  const data = await apiRequest(`/api/model/models${query}`);
  const models = data?.models || normalizeItems(data) || [];
  const modelSelect = el('modelName');
  const selectedModel = preferredModel || modelSelect?.value || '';
  if (modelSelect) {
    modelSelect.innerHTML = '';
    models.forEach((m) => {
      const opt = document.createElement('option');
      opt.value = m;
      opt.textContent = m;
      modelSelect.appendChild(opt);
    });
    if (selectedModel && models.includes(selectedModel)) modelSelect.value = selectedModel;
    else if (models.length) modelSelect.value = models[0];
  }
  setStatus('modelStatus', models.length ? `已加载 ${models.length} 个模型` : '未返回可用模型');
}

async function loadImageModels(preferredImageModel = '') {
  const apiBase = el('modelImageApiBase').value.trim();
  const apiKey = el('modelImageApiKey').value.trim();
  setStatus('modelStatus', '正在加载生图可用模型...');
  const query = (!apiBase || !apiKey)
    ? ''
    : `?apiBase=${encodeURIComponent(apiBase)}&apiKey=${encodeURIComponent(apiKey)}`;
  const data = await apiRequest(`/api/model/models${query}`);
  const models = data?.models || normalizeItems(data) || [];
  const imageModelSelect = el('modelImageName');
  const selectedImageModel = preferredImageModel || imageModelSelect?.value || '';
  if (imageModelSelect) {
    imageModelSelect.innerHTML = '';
    models.forEach((m) => {
      const opt = document.createElement('option');
      opt.value = m;
      opt.textContent = m;
      imageModelSelect.appendChild(opt);
    });
    if (selectedImageModel && models.includes(selectedImageModel)) imageModelSelect.value = selectedImageModel;
    else if (models.length) imageModelSelect.value = models[0];
  }
  setStatus('modelStatus', models.length ? `已加载 ${models.length} 个生图模型` : '未返回可用生图模型');
}

async function testModelChat() {
  const apiBase = el('modelApiBase').value.trim();
  const apiKey = el('modelApiKey').value.trim();
  const model = el('modelName').value.trim();
  const prompt = el('modelChatInput').value.trim();
  if (!prompt) {
    alert('请输入测试消息');
    return;
  }
  setStatus('modelStatus', '正在请求模型...');
  const data = await apiRequest('/api/model/chat', {
    method: 'POST',
    body: { apiBase, apiKey, model, prompt }
  });
  el('modelChatOutput').value = data?.output || '';
  setStatus('modelStatus', '模型响应完成');
}

async function testModelImage() {
  const apiBase = el('modelImageApiBase')?.value?.trim() || '';
  const apiKey = el('modelImageApiKey')?.value?.trim() || '';
  const model = el('modelImageName')?.value?.trim() || '';
  const prompt = el('modelImageInput')?.value?.trim() || '';
  const size = el('modelImageSize')?.value?.trim() || '1024x1024';
  if (!prompt) {
    alert('请输入生图提示词');
    return;
  }
  setStatus('modelStatus', '正在生成测试图片...');
  const preview = el('modelImagePreview');
  const output = el('modelImageOutput');
  if (preview) preview.style.display = 'none';
  if (output) output.value = '';
  const data = await apiRequest('/api/model/image', {
    method: 'POST',
    body: { apiBase, apiKey, model, prompt, size }
  });
  const imageUrl = normalizeImageDataUrl(data?.imageUrl);
  if (!imageUrl) {
    throw new Error('image_result_empty');
  }
  if (preview) {
    preview.src = imageUrl;
    preview.style.display = 'block';
  }
  if (output) {
    output.value = imageUrl.startsWith('data:image/')
      ? `[data-url image] length=${imageUrl.length}`
      : imageUrl;
  }
  setStatus('modelStatus', '生图测试完成');
}

function normalizeImageDataUrl(url) {
  const raw = String(url || '').trim();
  if (!raw) return '';
  const secondDataIndex = raw.indexOf('data:image/', 12);
  if (raw.startsWith('data:image/') && secondDataIndex > 0) {
    return raw.slice(secondDataIndex);
  }
  return raw;
}

function formatCatalogInitStatus(s) {
  if (!s) return '类目结构缓存未同步';
  const running = !!s.running;
  const total = Number(s.total || 0);
  const completed = Number(s.completed || 0);
  const failed = Number(s.failed || 0);
  const current = String(s.current || '').trim();
  const msg = String(s.message || '').trim();
  if (running) {
    return `同步中 ${completed}/${total}，失败 ${failed}${current ? ` | ${current}` : ''}${msg ? ` | ${msg}` : ''}`;
  }
  return msg || `同步完成 ${completed}/${total}，失败 ${failed}`;
}

function setWarehouseStatus(message) {
  setStatus('catalogWarehouseSyncStatus', message);
}

function setAttrZhCleanStatus(message) {
  setStatus('catalogAttrZhCleanStatus', message);
}

async function loadCategoryCatalogInitStatus() {
  try {
    const data = await apiRequest('/api/ozon/catalog/warehouse/sync/status');
    categoryCatalogRunning = !!data?.running;
    updateDataActionButtons();
    setWarehouseStatus(formatCatalogInitStatus(data));
    if (data?.running) {
      if (!categoryCatalogPollTimer) {
        categoryCatalogPollTimer = setInterval(() => {
          loadCategoryCatalogInitStatus().catch(() => {});
        }, 3000);
      }
    } else if (categoryCatalogPollTimer) {
      clearInterval(categoryCatalogPollTimer);
      categoryCatalogPollTimer = null;
    }
  } catch (err) {
    categoryCatalogRunning = false;
    updateDataActionButtons();
    setWarehouseStatus(`读取同步状态失败: ${err.message}`);
  }
}

async function startCatalogWarehouseSync() {
  setWarehouseStatus('正在启动类目结构缓存同步...');
  await apiRequest('/api/ozon/catalog/warehouse/sync/start', { method: 'POST' });
  await loadCategoryCatalogInitStatus();
}

async function restartCatalogWarehouseValueSync() {
  setWarehouseStatus('正在重试在线属性值采集...');
  await apiRequest('/api/ozon/catalog/warehouse/sync/restart-values', { method: 'POST' });
  await loadCategoryCatalogInitStatus();
}

async function cleanDirtyAttributeZhMappings() {
  setAttrZhCleanStatus('正在批量清洗脏属性中文映射...');
  const data = await apiRequest('/api/ozon/catalog/warehouse/attribute-zh-clean', { method: 'POST' });
  const message = String(data?.message || '').trim()
    || `已清洗脏属性中文映射：属性ID ${Number(data?.dirtyAttributeCount || 0)} 个。`;
  setAttrZhCleanStatus(`${message} 建议随后执行“翻译本地缓存为中文”。`);
  await loadCatalogWarehouseStats().catch(() => {});
  await loadLocalTranslationMap().catch(() => {});
}

function formatLocalZhBackfillStatus(s) {
  if (!s) return '本地中文翻译未开始';
  const running = !!s.running;
  const translated = Number(s.translatedUnique || 0);
  const categoryAndAttr = Number(s.categoryAndAttributeUpdated || 0);
  const optionValue = Number(s.optionValueUpdated || 0);
  const msg = String(s.message || '').trim();
  if (running) {
    return `翻译中：术语 ${translated}，类目/属性更新 ${categoryAndAttr}，可选值更新 ${optionValue}${msg ? ` | ${msg}` : ''}`;
  }
  if (msg) return msg;
  return `翻译完成：术语 ${translated}，类目/属性更新 ${categoryAndAttr}，可选值更新 ${optionValue}`;
}

function setLocalZhBackfillStatus(message) {
  setStatus('catalogZhBackfillStatus', message);
}

async function loadLocalZhBackfillStatus() {
  try {
    const data = await apiRequest('/api/ozon/catalog/warehouse/zh-backfill/status');
    localZhBackfillRunning = !!data?.running;
    updateDataActionButtons();
    setLocalZhBackfillStatus(formatLocalZhBackfillStatus(data));
    if (localZhBackfillRunning) {
      if (!localZhBackfillPollTimer) {
        localZhBackfillPollTimer = setInterval(() => {
          loadLocalZhBackfillStatus().catch(() => {});
        }, 3000);
      }
    } else if (localZhBackfillPollTimer) {
      clearInterval(localZhBackfillPollTimer);
      localZhBackfillPollTimer = null;
    }
  } catch (err) {
    localZhBackfillRunning = false;
    updateDataActionButtons();
    setLocalZhBackfillStatus(`读取中文翻译状态失败: ${err.message}`);
  }
}

async function startLocalZhBackfill() {
  setLocalZhBackfillStatus('正在启动本地中文翻译...');
  await apiRequest('/api/ozon/catalog/warehouse/zh-backfill/start', { method: 'POST' });
  await loadLocalZhBackfillStatus();
}

function formatPercent(part, total) {
  if (!total) return '0.0%';
  return `${((part / total) * 100).toFixed(1)}%`;
}

function buildWarehouseStatsView(raw) {
  const toInt = (value) => {
    const num = Number(value);
    if (!Number.isFinite(num)) return 0;
    return Math.max(0, Math.round(num));
  };

  const leafTypes = toInt(raw?.leafTypes);
  const checkpoints = toInt(raw?.checkpoints);
  const attributesDone = toInt(raw?.attributesDone);
  const valuesDone = toInt(raw?.valuesDone);
  const errors = toInt(raw?.errors);
  const attributes = toInt(raw?.attributes);
  const typeAttributeMappings = toInt(raw?.typeAttributeMappings);
  const attributeValues = toInt(raw?.attributeValues);
  const categoryAttributeValues = toInt(raw?.categoryAttributeValues);
  const valueFetchSuccessAttrs = toInt(raw?.valueFetchSuccessAttrs);
  const valueFetchNotFoundAttrs = toInt(raw?.valueFetchNotFoundAttrs);
  const valueFetchEmptyAttrs = toInt(raw?.valueFetchEmptyAttrs);
  const translationTerms = toInt(raw?.translationTerms);
  const attributeZhMap = toInt(raw?.attributeZhMap);
  const categoryZh = toInt(raw?.categoryZh);
  const categoryTotal = toInt(raw?.categoryTotal);
  const attributeZh = toInt(raw?.attributeZh);
  const attributeTotal = toInt(raw?.attributeTotal);
  const attributeValueZh = toInt(raw?.attributeValueZh);
  const attributeValueTotal = toInt(raw?.attributeValueTotal);

  const sections = [
    {
      title: '同步进度',
      items: [
        ['末级类目类型', `${leafTypes}`],
        ['同步检查点', `${checkpoints}`],
        ['结构同步', `${attributesDone}/${leafTypes} (${formatPercent(attributesDone, leafTypes)})`],
        ['属性值同步', `${valuesDone}/${leafTypes} (${formatPercent(valuesDone, leafTypes)})`],
        ['失败类型数', `${errors}`]
      ]
    },
    {
      title: '缓存规模',
      items: [
        ['属性定义', `${attributes}`],
        ['类目-属性映射', `${typeAttributeMappings}`],
        ['全局可选值', `${attributeValues}`],
        ['类目特定可选值', `${categoryAttributeValues}`]
      ]
    },
    {
      title: '在线采集',
      items: [
        ['成功采集属性', `${valueFetchSuccessAttrs}`],
        ['接口不可用/未找到', `${valueFetchNotFoundAttrs}`],
        ['接口空结果', `${valueFetchEmptyAttrs}`]
      ]
    },
    {
      title: '中文覆盖',
      items: [
        ['本地翻译词条', `${translationTerms}`],
        ['属性 ID 中文映射', `${attributeZhMap}`],
        ['类目中文覆盖', `${categoryZh}/${categoryTotal} (${formatPercent(categoryZh, categoryTotal)})`],
        ['属性中文覆盖', `${attributeZh}/${attributeTotal} (${formatPercent(attributeZh, attributeTotal)})`],
        ['属性值中文覆盖', `${attributeValueZh}/${attributeValueTotal} (${formatPercent(attributeValueZh, attributeValueTotal)})`]
      ]
    }
  ];

  let note = '缓存概览已更新。';
  if (valueFetchSuccessAttrs === 0 && valueFetchNotFoundAttrs > 0) {
    note = '说明：当前账号对属性值接口可用性较低，编辑页会优先使用本地缓存并按需补拉。';
  } else if (valueFetchSuccessAttrs > 0 && valueFetchNotFoundAttrs > valueFetchSuccessAttrs) {
    note = '说明：部分属性值可在线获取，但失败比例偏高，建议继续通过编辑页按需回填缓存。';
  } else if (valueFetchSuccessAttrs > 0) {
    note = '说明：属性值接口基本可用，编辑页可选值会持续回填到本地缓存。';
  }

  return { sections, note };
}

function renderWarehouseStats(raw) {
  const cards = el('catalogWarehouseStatsCards');
  const output = el('catalogWarehouseStatsOutput');
  const view = buildWarehouseStatsView(raw || {});

  if (cards) {
    cards.innerHTML = '';
    view.sections.forEach((section) => {
      const card = document.createElement('div');
      card.className = 'stats-card';

      const title = document.createElement('div');
      title.className = 'stats-card-title';
      title.textContent = section.title;

      const list = document.createElement('div');
      list.className = 'stats-card-list';
      section.items.forEach(([label, value]) => {
        const item = document.createElement('div');
        item.className = 'stats-card-item';

        const labelEl = document.createElement('div');
        labelEl.className = 'stats-card-label';
        labelEl.textContent = label;

        const valueEl = document.createElement('div');
        valueEl.className = 'stats-card-value';
        valueEl.textContent = value;

        item.append(labelEl, valueEl);
        list.appendChild(item);
      });

      card.append(title, list);
      cards.appendChild(card);
    });
  }

  if (output) {
    output.textContent = view.note;
  }
}

async function loadCatalogWarehouseStats() {
  const cards = el('catalogWarehouseStatsCards');
  const output = el('catalogWarehouseStatsOutput');
  if (cards) {
    cards.innerHTML = '<div class="stats-empty">正在读取本地缓存概览...</div>';
  }
  if (output) output.textContent = '统计中...';
  const data = await apiRequest('/api/ozon/catalog/warehouse/stats');
  renderWarehouseStats(data);
}

function updateDataActionButtons() {
  const busy = categoryCatalogRunning || localZhBackfillRunning;
  ['catalogWarehouseSyncBtn', 'catalogWarehouseValueResyncBtn', 'catalogAttrZhCleanBtn', 'catalogZhBackfillBtn']
    .forEach((id) => {
      const node = el(id);
      if (!node) return;
      node.disabled = busy;
    });
}

async function loadOrders(nextPage = false) {
  const since = el('orderDateFrom').value;
  const to = el('orderDateTo').value;
  const statuses = el('orderStatuses').value.trim();
  const limit = Number(el('orderLimit').value || 50);
  if (!nextPage) {
    state.orderOffset = 0;
  } else {
    state.orderOffset += limit;
  }
  setStatus('orderStatus', '加载中...');
  try {
    const data = await apiRequest('/api/ozon/orders/list', {
      method: 'POST',
      body: {
        statuses: statuses || null,
        since: since || null,
        to: to || null,
        limit,
        offset: state.orderOffset
      }
    });
    state.orders = normalizeItems(data);
    el('orderOffset').textContent = state.orderOffset.toString();
    renderOrders();
    setStatus('orderStatus', `已加载 ${state.orders.length} 条`);
  } catch (err) {
    setStatus('orderStatus', `加载失败: ${err.message}`);
  }
}

function renderOrders() {
  renderList('orderList', state.orders, (order) => {
    const card = document.createElement('div');
    card.className = 'list-card';
    const title = document.createElement('div');
    title.className = 'card-title';
    title.textContent = pick(order, ['postingNumber', 'posting_number', 'orderId', 'order_id'], '订单');

    const sub = document.createElement('div');
    sub.className = 'card-sub';
    sub.textContent = pick(order, ['shipmentDateDisplay', 'shipment_date', 'createdAt', 'created_at']);

    const row = document.createElement('div');
    row.className = 'card-row';
    row.innerHTML = `状态: ${pick(order, ['statusText', 'status'])} | 金额: ${pick(order, ['totalPriceDisplay', 'total_price'], '-')}`;

    const detail = document.createElement('div');
    detail.className = 'card-sub';
    detail.textContent = pick(order, ['productsSummary', 'products_summary'], '');

    card.append(title, sub, row, detail);
    return card;
  });
}

async function loadProducts(nextPage = false, reset = false) {
  const offerIds = el('productOfferIds').value.trim();
  const productIds = el('productIds').value.trim();
  const limit = Number(el('productLimit').value || 50);
  if (reset) {
    state.productLastId = '-';
    el('productLastId').value = '-';
  }
  if (!nextPage) {
    state.productLastId = '-';
  }
  setStatus('productStatus', '加载中...');
  try {
    const data = await apiRequest('/api/ozon/products/list', {
      method: 'POST',
      body: {
        offerIds: offerIds || null,
        productIds: productIds || null,
        limit,
        lastId: state.productLastId === '-' ? null : state.productLastId
      }
    });
    state.products = normalizeItems(data);
    const lastId = data?.lastId ?? data?.last_id ?? data?.result?.lastId ?? data?.result?.last_id ?? state.productLastId;
    const total = data?.total ?? data?.totalCount ?? data?.result?.total ?? data?.result?.totalCount ?? state.productTotal;
    state.productLastId = lastId || state.productLastId;
    state.productTotal = total || state.productTotal;
    el('productLastId').value = state.productLastId || '-';
    el('productTotal').textContent = state.productTotal || '-';
    renderProducts();
    setStatus('productStatus', `已加载 ${state.products.length} 条`);
  } catch (err) {
    setStatus('productStatus', `加载失败: ${err.message}`);
  }
}

function renderProducts() {
  renderList('productList', state.products, (product) => {
    const card = document.createElement('div');
    card.className = 'list-card';

    const title = document.createElement('div');
    title.className = 'card-title';
    title.textContent = pick(product, ['offerId', 'offer_id', 'name'], '商品');

    const sub = document.createElement('div');
    sub.className = 'card-sub';
    sub.textContent = `Product ID: ${pick(product, ['productId', 'product_id'])}`;

    const row = document.createElement('div');
    row.className = 'card-row';
    row.innerHTML = `价格: ${pick(product, ['priceDisplay', 'price'], '-')}`;

    card.append(title, sub, row);
    return card;
  });
}

async function loadDrafts(options = {}) {
  const keepEditor = options.keepEditor ?? isViewActive('draft-edit');
  setStatus('draftStatus', '加载中...');
  try {
    const data = await apiRequest('/api/drafts?limit=200');
    state.drafts = normalizeItems(data);
    el('overviewDraftsCount').textContent = state.drafts.length.toString();
    el('draftCount').textContent = state.drafts.length.toString();
    renderDrafts();
    setStatus('draftStatus', `已加载 ${state.drafts.length} 条`);
    if (keepEditor && state.selectedDraft) {
      const latest = state.drafts.find((d) => d.id === state.selectedDraft.id);
      if (latest) fillDraftEditor(latest);
    }
  } catch (err) {
    setStatus('draftStatus', `加载失败: ${err.message}`);
  }
}

function parsePayload(item) {
  if (!item) return {};
  if (item.payload) return item.payload;
  if (item.payloadJson) {
    try {
      return JSON.parse(item.payloadJson);
    } catch {
      return {};
    }
  }
  return {};
}

function pickFirstText(payload, keys, fallback = "") {
  for (const key of keys) {
    const value = payload?.[key];
    if (typeof value === "string" && value.trim()) return value.trim();
  }
  return fallback;
}

function getPayloadImages(payload) {
  const fromArray = (arr) =>
    normalizeImageUrls(
      (Array.isArray(arr) ? arr : [])
        .map((item) => (typeof item === "string" ? item : item?.url))
        .filter(Boolean)
    );

  const direct = fromArray(payload?.images);
  if (direct.length) return direct;
  const selected = fromArray(payload?.images_selected);
  if (selected.length) return selected;
  const all = fromArray(payload?.images_all);
  if (all.length) return all;
  if (typeof payload?.primary_image === "string" && payload.primary_image) return normalizeImageUrls([payload.primary_image]);
  return [];
}

function normalizeImageUrls(list) {
  const seen = new Set();
  const result = [];
  (Array.isArray(list) ? list : []).forEach((item) => {
    const url = unproxyImageUrl(String(item || '').trim());
    if (!url || seen.has(url)) return;
    seen.add(url);
    result.push(url);
  });
  return result;
}

function proxyImageUrl(url) {
  if (!url) return "";
  if (url.startsWith("http://") || url.startsWith("https://")) {
    return `/api/image?url=${encodeURIComponent(url)}`;
  }
  return url;
}

function unproxyImageUrl(url) {
  const raw = String(url || '').trim();
  if (!raw) return '';
  if (!raw.includes('/api/image')) return raw;
  try {
    const parsed = new URL(raw, window.location.origin);
    const inner = parsed.searchParams.get('url');
    if (!inner) return raw;
    const decoded = decodeURIComponent(inner).trim();
    return decoded || raw;
  } catch {
    return raw;
  }
}

function getDraftTitle(payload) {
  const collectedTitle =
    (typeof payload?.collected_1688?.title === 'string' && payload.collected_1688.title.trim()) ||
    (typeof payload?.raw_1688?.title === 'string' && payload.raw_1688.title.trim()) ||
    '';
  if (collectedTitle) return collectedTitle;
  return pickFirstText(payload, ["title_raw", "title_zh", "title", "name"], "草稿");
}

function getDraftPrice(payload) {
  return pickFirstText(payload, ["price", "price_raw", "priceText"], "-");
}

function getDraftSourceUrl(payload) {
  return pickFirstText(payload, ["page_url", "source_url", "url"], "");
}

function tryParseObjectText(text) {
  const raw = String(text || '').trim();
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : null;
  } catch {
    return null;
  }
}

function normalizeCollected1688(payload) {
  const source = (payload?.collected_1688 && typeof payload.collected_1688 === 'object')
    ? payload.collected_1688
    : (payload?.raw_1688 && typeof payload.raw_1688 === 'object')
      ? payload.raw_1688
      : {};

  const fallbackTitle = pickFirstText(payload, ['title_raw', 'title_zh', 'title', 'name'], '');
  const fallbackPrice = pickFirstText(payload, ['price_raw', 'price', 'priceText'], '');
  const fallbackAttributes = Array.isArray(payload?.attributes_raw) ? payload.attributes_raw : [];
  const fallbackDetailPoints = Array.isArray(payload?.detail_points_raw) ? payload.detail_points_raw : [];
  const fallbackImages = getPayloadImages(payload);

  return {
    source_site: source.source_site || payload?.source_site || payload?.source || '1688',
    page_url: source.page_url || payload?.page_url || payload?.source_url || payload?.url || '',
    title: source.title || fallbackTitle,
    price: source.price || fallbackPrice,
    price_range: source.price_range || '',
    shop_name: source.shop_name || source.shopName || '',
    shop_url: source.shop_url || source.shopUrl || '',
    category_breadcrumb: Array.isArray(source.category_breadcrumb) ? source.category_breadcrumb : (Array.isArray(source.categoryBreadcrumb) ? source.categoryBreadcrumb : []),
    min_order_qty: source.min_order_qty || source.minOrderQty || '',
    unit: source.unit || '',
    freight_info: source.freight_info || source.freightInfo || '',
    attributes: Array.isArray(source.attributes) ? source.attributes : fallbackAttributes,
    sku_options: Array.isArray(source.sku_options) ? source.sku_options : (Array.isArray(source.skuOptions) ? source.skuOptions : []),
    detail_points: Array.isArray(source.detail_points) ? source.detail_points : (Array.isArray(source.detailPoints) ? source.detailPoints : fallbackDetailPoints),
    detail_text: String(source.detail_text || '').trim(),
    detail_html_snippet: String(source.detail_html_snippet || source.detailHtmlSnippet || '').trim(),
    meta_description: String(source.meta_description || source.metaDescription || payload?.meta_description_raw || '').trim(),
    video_urls: Array.isArray(source.video_urls) ? source.video_urls : (Array.isArray(source.videoUrls) ? source.videoUrls : []),
    image_urls: Array.isArray(source.image_urls) ? source.image_urls : (Array.isArray(source.imageUrls) ? source.imageUrls : fallbackImages),
    text_blocks: Array.isArray(source.text_blocks) ? source.text_blocks : (Array.isArray(source.textBlocks) ? source.textBlocks : []),
    script_snippets: Array.isArray(source.script_snippets) ? source.script_snippets : (Array.isArray(source.scriptSnippets) ? source.scriptSnippets : [])
  };
}

function toMultilineText(values) {
  return (Array.isArray(values) ? values : [])
    .map((x) => String(x || '').trim())
    .filter(Boolean)
    .join('\n');
}

function parseMultilineText(value, max = 400) {
  return String(value || '')
    .split(/\r?\n/)
    .map((x) => x.trim())
    .filter(Boolean)
    .slice(0, max);
}

function fillCollectedEditor(payload) {
  const collected = normalizeCollected1688(payload);
  editorEl('draftCollectedTitle').value = collected.title || '';
  editorEl('draftCollectedPrice').value = collected.price_range || collected.price || '';
  editorEl('draftCollectedMoq').value = collected.min_order_qty || '';
  editorEl('draftCollectedUnit').value = collected.unit || '';
  editorEl('draftCollectedShop').value = [collected.shop_name, collected.shop_url].filter(Boolean).join(' / ');
  editorEl('draftCollectedCategoryPath').value = (collected.category_breadcrumb || []).join(' / ');
  editorEl('draftCollectedAttributesText').value = toMultilineText(collected.attributes);
  editorEl('draftCollectedDetailPointsText').value = toMultilineText(collected.detail_points);
  editorEl('draftCollectedJson').value = JSON.stringify(collected, null, 2);
}

function readCollectedEditor(originalPayload = {}) {
  const base = normalizeCollected1688(originalPayload);
  const jsonText = editorEl('draftCollectedJson')?.value?.trim() || '';
  const parsedFromJson = tryParseObjectText(jsonText);
  const parsed = parsedFromJson ? { ...base, ...parsedFromJson } : { ...base };

  const title = editorEl('draftCollectedTitle')?.value?.trim() || '';
  const priceText = editorEl('draftCollectedPrice')?.value?.trim() || '';
  const moq = editorEl('draftCollectedMoq')?.value?.trim() || '';
  const unit = editorEl('draftCollectedUnit')?.value?.trim() || '';
  const shopText = editorEl('draftCollectedShop')?.value?.trim() || '';
  const categoryPath = editorEl('draftCollectedCategoryPath')?.value?.trim() || '';
  const attrsText = editorEl('draftCollectedAttributesText')?.value || '';
  const pointsText = editorEl('draftCollectedDetailPointsText')?.value || '';

  if (title) parsed.title = title;
  if (priceText) {
    parsed.price = priceText;
    parsed.price_range = priceText;
  }
  parsed.min_order_qty = moq;
  parsed.unit = unit;
  if (shopText) {
    const [shopName, ...rest] = shopText.split('/');
    parsed.shop_name = (shopName || '').trim();
    parsed.shop_url = rest.join('/').trim();
  }
  parsed.category_breadcrumb = categoryPath
    ? categoryPath.split('/').map((x) => x.trim()).filter(Boolean)
    : [];
  parsed.attributes = parseMultilineText(attrsText, 300);
  parsed.detail_points = parseMultilineText(pointsText, 400);
  if (!parsed.detail_text) {
    parsed.detail_text = parsed.detail_points.join('\n');
  }

  return {
    collected: parsed,
    jsonValid: !jsonText || !!parsedFromJson
  };
}

function getDraftTags(payload) {
  const tags = payload?.tags_zh || payload?.tags || payload?.tags_ru || [];
  return Array.isArray(tags) ? tags.filter(Boolean).slice(0, 8) : [];
}

function getDraftOfferId(payload) {
  const ozon = payload?.ozon_item || {};
  const raw = ozon.offer_id || payload?.offer_id || '';
  const value = String(raw || '').trim();
  return value || '-';
}

function editorEl(id) {
  return document.getElementById(id);
}

function setEditorStatus(text) {
  const node = editorEl('draftEditorStatus');
  if (node) node.textContent = text;
}

function showReadonlyTextDialog(title, content) {
  const existing = document.getElementById('aiRawDialogOverlay');
  if (existing) existing.remove();

  const overlay = document.createElement('div');
  overlay.id = 'aiRawDialogOverlay';
  overlay.style.position = 'fixed';
  overlay.style.inset = '0';
  overlay.style.background = 'rgba(0,0,0,0.45)';
  overlay.style.display = 'flex';
  overlay.style.alignItems = 'center';
  overlay.style.justifyContent = 'center';
  overlay.style.zIndex = '9999';

  const panel = document.createElement('div');
  panel.style.width = 'min(980px, 92vw)';
  panel.style.maxHeight = '82vh';
  panel.style.background = '#fff';
  panel.style.borderRadius = '12px';
  panel.style.border = '1px solid #ddd';
  panel.style.display = 'flex';
  panel.style.flexDirection = 'column';
  panel.style.overflow = 'hidden';

  const header = document.createElement('div');
  header.style.display = 'flex';
  header.style.justifyContent = 'space-between';
  header.style.alignItems = 'center';
  header.style.padding = '10px 12px';
  header.style.borderBottom = '1px solid #eee';

  const h = document.createElement('div');
  h.textContent = title || 'AI 原始返回全文';
  h.style.fontWeight = '700';
  h.style.fontSize = '14px';

  const close = document.createElement('button');
  close.type = 'button';
  close.textContent = '关闭';
  close.className = 'ghost';
  close.addEventListener('click', () => overlay.remove());

  header.append(h, close);

  const textarea = document.createElement('textarea');
  textarea.readOnly = true;
  textarea.value = String(content || '');
  textarea.style.width = '100%';
  textarea.style.height = '60vh';
  textarea.style.border = 'none';
  textarea.style.padding = '12px';
  textarea.style.resize = 'none';
  textarea.style.outline = 'none';
  textarea.style.fontFamily = '"JetBrains Mono","Fira Code",monospace';
  textarea.style.fontSize = '12px';

  panel.append(header, textarea);
  overlay.appendChild(panel);
  overlay.addEventListener('click', (e) => {
    if (e.target === overlay) overlay.remove();
  });
  document.body.appendChild(overlay);
}

function updateRuZhPreview() {
  const nameZh = editorEl('draftFieldName')?.value?.trim() || '-';
  const descZh = editorEl('draftFieldDescription')?.value?.trim() || '-';
  const tagsZh = editorEl('draftFieldTags')?.value?.trim() || '-';
  const namePreview = editorEl('draftFieldNameZhPreview');
  const descPreview = editorEl('draftFieldDescriptionZhPreview');
  const tagsPreview = editorEl('draftFieldTagsZhPreview');
  if (namePreview) namePreview.textContent = nameZh;
  if (descPreview) descPreview.textContent = descZh;
  if (tagsPreview) tagsPreview.textContent = tagsZh;
}

function hasCyrillic(text) {
  return /[\u0400-\u04FF]/.test(String(text || ''));
}

function buildEditorSnapshot(ozonItem, attributes, collected) {
  return {
    saved_at: new Date().toISOString(),
    title_zh: editorEl('draftFieldName')?.value?.trim() || '',
    title_ru: editorEl('draftFieldNameRu')?.value?.trim() || '',
    description_zh: editorEl('draftFieldDescription')?.value?.trim() || '',
    description_ru: editorEl('draftFieldDescriptionRu')?.value?.trim() || '',
    tags_zh: parseTagsInput(editorEl('draftFieldTags')?.value || ''),
    tags_ru: parseTagsInput(editorEl('draftFieldTagsRu')?.value || ''),
    offer_id: ozonItem?.offer_id || '',
    model_name: ozonItem?.model_name || '',
    price: ozonItem?.price || '',
    currency_code: ozonItem?.currency_code || 'CNY',
    description_category_id: ozonItem?.description_category_id || null,
    type_id: ozonItem?.type_id || null,
    depth: ozonItem?.depth ?? null,
    width: ozonItem?.width ?? null,
    height: ozonItem?.height ?? null,
    weight: ozonItem?.weight ?? null,
    images: Array.isArray(ozonItem?.images) ? ozonItem.images : [],
    attributes: Array.isArray(attributes) ? attributes : [],
    collected_1688: collected && typeof collected === 'object' ? collected : {},
    category_candidates: Array.isArray(draftCategoryCandidates) ? draftCategoryCandidates : [],
    category_recommendation: draftCategoryRecommendMeta && typeof draftCategoryRecommendMeta === 'object'
      ? { ...draftCategoryRecommendMeta }
      : null
  };
}

function formatDraftStatusText(draft, payload) {
  const statusRaw = String(draft?.status || '').trim().toLowerCase();
  const publish = payload?.ozon_publish || null;
  const publishState = String(publish?.state || '').trim().toLowerCase();
  const infoItems = Array.isArray(publish?.info_response?.result?.items) ? publish.info_response.result.items : [];
  const hasImported = infoItems.some((x) => String(x?.status || '').toLowerCase() === 'imported');
  const hasSkipped = infoItems.some((x) => String(x?.status || '').toLowerCase() === 'skipped');

  if (hasImported || hasSkipped || publishState === 'checked' || publishState === 'submitted') return '已上架';
  if (statusRaw === 'draft') return '草稿';
  if (statusRaw === 'failed' || publishState === 'failed') return '失败';
  return draft?.status || 'draft';
}

function getCategoryNodeId(node) {
  if (!node || typeof node !== 'object') return null;
  return (
    node.description_category_id ??
    node.descriptionCategoryId ??
    node.category_id ??
    node.categoryId ??
    node.id ??
    null
  );
}

function getCategoryNodeName(node) {
  if (!node || typeof node !== 'object') return '';
  const categoryZh = String(node.category_name_zh ?? node.categoryNameZh ?? '').trim();
  const typeZh = String(node.type_name_zh ?? node.typeNameZh ?? '').trim();
  if (categoryZh && hasChineseText(categoryZh)) return categoryZh;
  if (typeZh && hasChineseText(typeZh)) return typeZh;
  return (
    node.category_name ??
    node.categoryName ??
    node.title ??
    node.name ??
    node.label ??
    node.type_name ??
    node.typeName ??
    ''
  );
}

function getCategoryNodeChildren(node) {
  if (!node || typeof node !== 'object') return [];
  const children = node.children ?? node.items ?? node.subcategories ?? [];
  return Array.isArray(children) ? children : [];
}

function normalizeCategoryList(tree) {
  if (!tree) return [];
  if (typeof tree === 'string') {
    try {
      tree = JSON.parse(tree);
    } catch {
      return [];
    }
  }
  if (tree && typeof tree === 'object' && typeof tree.result === 'string') {
    try {
      tree = { ...tree, result: JSON.parse(tree.result) };
    } catch {
      // ignore
    }
  }
  if (Array.isArray(tree)) return tree;
  if (Array.isArray(tree.result)) return tree.result;
  if (tree.result && Array.isArray(tree.result.items)) return tree.result.items;
  if (Array.isArray(tree.data)) return tree.data;
  if (tree.data && Array.isArray(tree.data.items)) return tree.data.items;
  if (Array.isArray(tree.items)) return tree.items;
  if (tree.items && Array.isArray(tree.items.items)) return tree.items.items;
  const found = findCategoryListDeep(tree, 6);
  return found.length ? found : [];
}

function findCategoryListDeep(node, depth) {
  if (!node || depth < 0) return [];
  if (Array.isArray(node)) {
    const hasCategory = node.some((item) => getCategoryNodeId(item) != null);
    if (hasCategory) return node;
    for (const item of node) {
      const found = findCategoryListDeep(item, depth - 1);
      if (found.length) return found;
    }
    return [];
  }
  if (typeof node === 'object') {
    const keys = ['category_tree', 'categories', 'items', 'result', 'data', 'children'];
    for (const key of keys) {
      if (node[key] !== undefined) {
        const found = findCategoryListDeep(node[key], depth - 1);
        if (found.length) return found;
      }
    }
    for (const value of Object.values(node)) {
      const found = findCategoryListDeep(value, depth - 1);
      if (found.length) return found;
    }
  }
  return [];
}

async function loadDraftCategoryTree() {
  if (state.categoryTree) return state.categoryTree;
  const data = await apiRequest('/api/ozon/categories/tree', {
    method: 'POST',
    body: { forceRefresh: false }
  });
  let normalized = data;
  if (typeof normalized === 'string') {
    try {
      normalized = JSON.parse(normalized);
    } catch {
      normalized = data;
    }
  }
  state.categoryTree = normalized;
  return normalized;
}

function filterCategoryNodes(list) {
  return (Array.isArray(list) ? list : []).filter((node) => getCategoryNodeId(node) != null);
}

function getCategoryChildrenOnly(node) {
  const children = getCategoryNodeChildren(node);
  const direct = filterCategoryNodes(children);
  if (direct.length) return direct;
  const lifted = [];
  const walk = (items, depth) => {
    if (!Array.isArray(items) || depth > 6) return;
    items.forEach((item) => {
      const id = getCategoryNodeId(item);
      if (id != null) {
        lifted.push(item);
        return;
      }
      walk(getCategoryNodeChildren(item), depth + 1);
    });
  };
  walk(children, 0);
  return lifted;
}

function getTypeNodeId(node) {
  if (!node || typeof node !== 'object') return null;
  return node.type_id ?? node.typeId ?? null;
}

function getTypeNodeName(node) {
  if (!node || typeof node !== 'object') return '';
  const typeZh = String(node.type_name_zh ?? node.typeNameZh ?? '').trim();
  if (typeZh && hasChineseText(typeZh)) return typeZh;
  return node.type_name ?? node.typeName ?? '';
}

function hasChineseText(text) {
  return /[\u4e00-\u9fff]/.test(String(text || ''));
}

function getLocalizedText(text) {
  const key = String(text || '').trim();
  if (!key) return '';
  const localized = String(state.translationCache[key] || '').trim();
  return localized && hasChineseText(localized) ? localized : key;
}

function queueTranslations(texts) {
  if (!AUTO_TRANSLATE_CATEGORY_ATTR_ZH) return;
  const pendingMap = state.translationPending || {};
  const queue = state.translationQueue || [];
  texts
    .map((x) => String(x || '').trim())
    .filter(Boolean)
    .forEach((text) => {
      if (state.translationCache[text]) return;
      if (pendingMap[text]) return;
      pendingMap[text] = true;
      queue.push(text);
    });
  state.translationPending = pendingMap;
  state.translationQueue = queue;
  if (state.translationTimer) return;
  state.translationTimer = setTimeout(() => {
    state.translationTimer = null;
    flushTranslationQueue().catch(() => {});
  }, 180);
}

async function flushTranslationQueue() {
  if (!AUTO_TRANSLATE_CATEGORY_ATTR_ZH) {
    state.translationQueue = [];
    state.translationPending = {};
    if (state.translationTimer) {
      clearTimeout(state.translationTimer);
      state.translationTimer = null;
    }
    return;
  }
  const queue = state.translationQueue || [];
  if (!queue.length) return;
  const batch = queue.splice(0, 30);
  state.translationQueue = queue;
  const map = await translateTextsWithModel(batch);
  batch.forEach((source) => {
    const translated = map?.[source];
    state.translationCache[source] = translated && String(translated).trim()
      ? String(translated).trim()
      : source;
    delete state.translationPending[source];
  });

  const currentCategoryId = editorEl('draftFieldCategoryId')?.value || null;
  const currentTypeId = editorEl('draftFieldTypeId')?.value || null;
  if (state.categoryTree) {
    renderCategorySelects(state.categoryTree, currentCategoryId, currentTypeId);
  }
  if (Array.isArray(draftAttributeCatalog) && draftAttributeCatalog.length) {
    renderDraftAttributeFields(draftAttributeCatalog, draftAutoAttributes);
  }

  if ((state.translationQueue || []).length) {
    state.translationTimer = setTimeout(() => {
      state.translationTimer = null;
      flushTranslationQueue().catch(() => {});
    }, 180);
  }
}

function queuePreviewTranslations(texts) {
  if (state.previewTranslationNoModel) return;
  const pendingMap = state.previewTranslationPending || {};
  const failedMap = state.previewTranslationFailed || {};
  const queue = state.previewTranslationQueue || [];
  texts
    .map((x) => String(x || '').trim())
    .filter(Boolean)
    .forEach((text) => {
      if (hasChineseText(text)) return;
      const cached = String(state.translationCache?.[text] || '').trim();
      if (cached && hasChineseText(cached)) return;
      if (Number(failedMap[text] || 0) >= 3) return;
      if (pendingMap[text]) return;
      pendingMap[text] = true;
      queue.push(text);
    });
  // prevent runaway queue growth on large renders
  if (queue.length > 500) {
    queue.splice(500);
  }
  state.previewTranslationPending = pendingMap;
  state.previewTranslationQueue = queue;
  if (state.previewTranslationTimer) return;
  state.previewTranslationTimer = setTimeout(() => {
    state.previewTranslationTimer = null;
    flushPreviewTranslationQueue().catch(() => {});
  }, 320);
}

async function flushPreviewTranslationQueue() {
  const queue = state.previewTranslationQueue || [];
  if (!queue.length) return;
  const batch = queue.splice(0, 20);
  state.previewTranslationQueue = queue;
  const map = await translateTextsWithModel(batch);
  const hasAnyMapped = !!(map && typeof map === 'object' && Object.keys(map).length > 0);
  const failedMap = state.previewTranslationFailed || {};
  batch.forEach((source) => {
    const translated = String(map?.[source] || '').trim();
    if (translated && hasChineseText(translated)) {
      state.translationCache[source] = translated;
      delete failedMap[source];
    } else if (hasAnyMapped && Object.prototype.hasOwnProperty.call(map, source)) {
      failedMap[source] = Math.min(9, Number(failedMap[source] || 0) + 1);
    }
    delete state.previewTranslationPending[source];
  });
  state.previewTranslationFailed = failedMap;

  if (isViewActive('draft-edit')) {
    refreshDraftAttrZhPreviews();
  }

  if ((state.previewTranslationQueue || []).length) {
    state.previewTranslationTimer = setTimeout(() => {
      state.previewTranslationTimer = null;
      flushPreviewTranslationQueue().catch(() => {});
    }, 320);
  }
}

function refreshDraftAttrZhPreviews() {
  const container = editorEl('draftAttrFields');
  if (!container) return;
  const rows = Array.from(container.querySelectorAll('.attr-field-row'));
  rows.forEach((row) => {
    const input = row.querySelector('.attr-editor-input');
    const zhPreview = row.querySelector('.attr-field-zh');
    if (!input || !zhPreview) return;
    const raw = String(input.value || '').trim();
    if (!raw) {
      zhPreview.textContent = '-';
      return;
    }
    const parts = raw
      .split(/[#\n]/)
      .map((x) => String(x || '').trim())
      .filter(Boolean);
    if (!parts.length) {
      zhPreview.textContent = '-';
      return;
    }
    queuePreviewTranslations(parts);
    zhPreview.textContent = parts.map((x) => getLocalizedText(x)).filter(Boolean).join('#') || '-';
  });
}

async function translateTextsWithModel(texts) {
  const unique = Array.from(new Set((texts || []).map((x) => String(x || '').trim()).filter(Boolean)));
  if (!unique.length) return {};
  let apiBase = el('modelApiBase')?.value?.trim() || '';
  let apiKey = el('modelApiKey')?.value?.trim() || '';
  let model = el('modelName')?.value?.trim() || '';
  const runtime = state.translationModelRuntime && typeof state.translationModelRuntime === 'object'
    ? state.translationModelRuntime
    : null;
  if (!model && runtime?.model) model = String(runtime.model || '').trim();
  if (!apiBase && runtime?.apiBase) apiBase = String(runtime.apiBase || '').trim();
  if (!apiKey && runtime?.apiKey) apiKey = String(runtime.apiKey || '').trim();
  if (!model) {
    try {
      const settings = await apiRequest('/api/model/settings');
      const fallbackModel = String(settings?.model || '').trim();
      const fallbackApiBase = String(settings?.apiBase || '').trim();
      const fallbackApiKey = String(settings?.apiKey || '').trim();
      if (fallbackModel) model = fallbackModel;
      if (!apiBase && fallbackApiBase) apiBase = fallbackApiBase;
      if (!apiKey && fallbackApiKey) apiKey = fallbackApiKey;
      if (model) {
        state.translationModelRuntime = {
          model,
          apiBase,
          apiKey,
          loadedAt: Date.now()
        };
      }
    } catch {
      // ignore
    }
  }
  if (!model) {
    state.previewTranslationNoModel = true;
    return {};
  }
  state.previewTranslationNoModel = false;
  state.translationModelRuntime = {
    model,
    apiBase,
    apiKey,
    loadedAt: Date.now()
  };

  const prompt =
    '把以下俄文短语翻译成简体中文，仅返回 JSON。格式：{"translations":[{"source":"...","zh":"..."}]}\\n' +
    `输入：${JSON.stringify(unique)}`;

  try {
    const data = await apiRequest('/api/model/chat', {
      method: 'POST',
      body: { apiBase, apiKey, model, prompt }
    });
    const outputText = data?.output || '';
    const normalizedOutputText = unwrapPossiblyEncodedModelText(outputText);
    const parsed = tryParseJsonFromText(normalizedOutputText);
    const result = {};
    const list = Array.isArray(parsed?.translations) ? parsed.translations : [];
    list.forEach((item) => {
      const source = String(item?.source || '').trim();
      const zh = String(item?.zh || '').trim();
      if (!source) return;
      result[source] = zh || source;
    });
    if (Object.keys(result).length > 0) {
      const done = new Set(Object.keys(result));
      const missing = unique.filter((x) => !done.has(x) || !hasChineseText(result[x]));
      if (!missing.length) return result;
    }
  } catch {
    // fallback below
  }

  try {
    const data = await apiRequest('/api/ozon/categories/translate', {
      method: 'POST',
      body: { names: unique }
    });
    const map = data?.translations && typeof data.translations === 'object' ? data.translations : {};
    const result = {};
    unique.forEach((source) => {
      const zh = String(map?.[source] || '').trim();
      if (zh) result[source] = zh;
    });
    const unresolved = unique.filter((x) => !hasChineseText(String(result[x] || '')));
    if (!unresolved.length) return result;

    // Robust fallback for models that do not follow JSON strictly:
    // ask for plain line-by-line output and map by order.
    const linePrompt =
      '将以下俄文短语翻译成简体中文。按相同顺序逐行输出对应翻译。' +
      '只输出翻译后的中文行，不要编号，不要解释，不要空行。\\n' +
      unresolved.join('\\n');
    const lineResp = await apiRequest('/api/model/chat', {
      method: 'POST',
      body: { apiBase, apiKey, model, prompt: linePrompt }
    });
    const raw = unwrapPossiblyEncodedModelText(lineResp?.output || '');
    const lines = String(raw || '')
      .split(/\r?\n/)
      .map((x) => x.trim())
      .filter(Boolean);
    if (lines.length) {
      const count = Math.min(lines.length, unresolved.length);
      for (let i = 0; i < count; i += 1) {
        const zh = String(lines[i] || '').trim();
        if (zh && hasChineseText(zh)) {
          result[unresolved[i]] = zh;
        }
      }
    }
    return result;
  } catch {
    return {};
  }
}

function getTypeChildren(rawChildren) {
  return (Array.isArray(rawChildren) ? rawChildren : []).filter((node) => getTypeNodeId(node) != null);
}

function collectTypeNodesDeep(rawChildren, depth = 0, acc = []) {
  if (!Array.isArray(rawChildren) || depth > 6) return acc;
  rawChildren.forEach((node) => {
    const typeId = getTypeNodeId(node);
    if (typeId != null) {
      acc.push(node);
      return;
    }
    collectTypeNodesDeep(getCategoryNodeChildren(node), depth + 1, acc);
  });
  return acc;
}

function findTypeNameById(categoryId, typeId) {
  if (!categoryId || !typeId || !state.categoryTree) return '';
  const categories = filterCategoryNodes(normalizeCategoryList(state.categoryTree));
  const categoryNode = findCategoryNodeById(categories, categoryId);
  if (!categoryNode) return '';
  const rawChildren = getCategoryNodeChildren(categoryNode);
  const typeNodes = collectTypeNodesDeep(rawChildren);
  const match = typeNodes.find((node) => String(getTypeNodeId(node)) === String(typeId));
  return match ? (getTypeNodeName(match) || '') : '';
}

function collectCategoryTypePairs(nodes, out = []) {
  (Array.isArray(nodes) ? nodes : []).forEach((node) => {
    const categoryId = getCategoryNodeId(node);
    if (categoryId == null) return;
    const rawChildren = getCategoryNodeChildren(node);
    const typeChildren = getTypeChildren(rawChildren);
    typeChildren.forEach((typeNode) => {
      const typeId = getTypeNodeId(typeNode);
      if (typeId == null) return;
      out.push({ categoryId: String(categoryId), typeId: String(typeId) });
    });
    collectCategoryTypePairs(getCategoryChildrenOnly(node), out);
  });
  return out;
}

function ensureEditorCategoryTypeConsistency(options = {}) {
  const { updateUi = true, silent = true } = options;
  const categoryId = String(editorEl('draftFieldCategoryId')?.value || '').trim();
  const typeId = String(editorEl('draftFieldTypeId')?.value || '').trim();
  if (!typeId || !state.categoryTree) return { valid: true, fixed: false };

  const categories = filterCategoryNodes(normalizeCategoryList(state.categoryTree));
  const pairs = collectCategoryTypePairs(categories);
  if (!pairs.length) return { valid: true, fixed: false };

  const exact = pairs.some((x) => x.categoryId === categoryId && x.typeId === typeId);
  if (exact) return { valid: true, fixed: false };

  const byType = pairs.find((x) => x.typeId === typeId);
  if (!byType) {
    editorEl('draftFieldTypeId').value = '';
    if (updateUi) renderCategorySelects(state.categoryTree, categoryId || null, null);
    if (!silent) setEditorStatus('当前 type_id 无效，已清空，请重新选择末级类目');
    return { valid: false, fixed: true };
  }

  editorEl('draftFieldCategoryId').value = byType.categoryId;
  if (updateUi) renderCategorySelects(state.categoryTree, byType.categoryId, typeId);
  if (!silent) setEditorStatus(`已自动修正类目关系：category ${categoryId || '-'} -> ${byType.categoryId}, type ${typeId}`);
  return { valid: true, fixed: true };
}

function findCategoryNodeById(nodes, targetId) {
  for (const node of nodes) {
    const id = getCategoryNodeId(node);
    if (id != null && String(id) === String(targetId)) {
      return node;
    }
    const children = getCategoryChildrenOnly(node);
    if (children.length) {
      const found = findCategoryNodeById(children, targetId);
      if (found) return found;
    }
  }
  return null;
}

// type_name is treated as the leaf category node; no extra dynamic inputs.

function renderCategorySelects(tree, selectedId = null, selectedTypeId = null) {
  const container = editorEl('draftCategorySelects');
  const selectedLabel = editorEl('draftCategorySelected');
  const displayInput = editorEl('draftCategoryDisplay');
  const picker = editorEl('draftCategoryPicker');
  if (!container) return;
  if (picker) picker.classList.toggle('is-open', !!state.categoryPanelOpen);
  container.innerHTML = '';

  const categories = filterCategoryNodes(normalizeCategoryList(tree));
  if (!categories.length) {
    if (selectedLabel) selectedLabel.textContent = '未加载类目';
    if (displayInput) displayInput.value = '';
    editorEl('draftFieldCategoryId').value = '';
    return;
  }

  const path = selectedId ? findCategoryPath(categories, selectedId) : [];
  if (path.length) {
    for (let i = 0; i < path.length - 1; i += 1) {
      const key = String(path[i]);
      if (typeof state.categoryExpanded[key] === 'undefined') {
        state.categoryExpanded[key] = true;
      }
    }
  }

  const root = document.createElement('div');
  root.className = 'category-tree-root';
  root.appendChild(renderCategoryTreeLevel(categories, 0, path, selectedId, selectedTypeId));
  container.appendChild(root);

  if (selectedId && path.length) {
    const names = findCategoryPathNames(categories, selectedId);
    let typeName = '';
    if (selectedTypeId) {
      typeName = findTypeNameById(selectedId, selectedTypeId);
    }
    const fullNames = typeName ? [...names, typeName] : names;
    queueTranslations(fullNames);
    const localizedNames = fullNames.map((x) => getLocalizedText(x));
    queueTranslations(names);
    if (selectedLabel) {
      selectedLabel.textContent = selectedTypeId
        ? `type_id: ${selectedTypeId}`
        : `description_category_id: ${selectedId}`;
    }
    if (displayInput) displayInput.value = localizedNames.join(' / ') || String(selectedId);
    editorEl('draftFieldCategoryId').value = String(selectedId);
  } else {
    if (selectedLabel) selectedLabel.textContent = '请选择末级类目';
    if (displayInput) displayInput.value = '';
    editorEl('draftFieldCategoryId').value = '';
  }
  renderDraftCategoryCandidates();
}

function normalizeDraftCategoryCandidates(list) {
  const map = new Map();
  (Array.isArray(list) ? list : []).forEach((item) => {
    const categoryId = Number(item?.descriptionCategoryId || item?.categoryId || 0);
    const typeId = Number(item?.typeId || 0);
    if (!categoryId || !typeId) return;
    const key = `${categoryId}:${typeId}`;
    if (map.has(key)) return;
    map.set(key, {
      descriptionCategoryId: categoryId,
      typeId,
      categoryPathRu: String(item?.categoryPathRu || item?.pathRu || '').trim(),
      categoryPathZh: String(item?.categoryPathZh || item?.pathZh || '').trim(),
      typeName: String(item?.typeName || item?.name || '').trim(),
      typeNameZh: String(item?.typeNameZh || item?.nameZh || '').trim(),
      score: Number(item?.score || item?.confidence || 0),
      source: String(item?.source || '').trim()
    });
  });
  return Array.from(map.values());
}

function setDraftCategoryCandidates(list, meta = null) {
  draftCategoryCandidates = normalizeDraftCategoryCandidates(list);
  draftCategoryRecommendMeta = meta && typeof meta === 'object' ? { ...meta } : null;
  renderDraftCategoryCandidates();
}

async function applyDraftCategoryCandidate(candidate) {
  const categoryId = Number(candidate?.descriptionCategoryId || 0);
  const typeId = Number(candidate?.typeId || 0);
  if (!categoryId || !typeId) return;
  editorEl('draftFieldCategoryId').value = String(categoryId);
  editorEl('draftFieldTypeId').value = String(typeId);
  if (!state.categoryTree) {
    await loadDraftCategoryTree();
  }
  renderCategorySelects(state.categoryTree || [], String(categoryId), String(typeId));
  renderDraftCategoryCandidates();
  await triggerCategoryAttrAutoLoad();
}

function renderDraftCategoryCandidates() {
  const wrap = editorEl('draftCategoryCandidatePanel');
  const listEl = editorEl('draftCategoryCandidateList');
  const hintEl = editorEl('draftCategoryCandidateHint');
  if (!wrap || !listEl) return;
  const candidates = Array.isArray(draftCategoryCandidates) ? draftCategoryCandidates : [];
  const selectedCategoryId = Number(editorEl('draftFieldCategoryId')?.value || 0);
  const selectedTypeId = Number(editorEl('draftFieldTypeId')?.value || 0);
  listEl.innerHTML = '';

  if (hintEl) {
    if (candidates.length) {
      const sourceText = String(draftCategoryRecommendMeta?.source || '').trim();
      const confidence = Number(draftCategoryRecommendMeta?.confidence || 0);
      const parts = [];
      if (sourceText) parts.push(`来源: ${sourceText}`);
      if (confidence > 0) parts.push(`置信度: ${confidence.toFixed(2)}`);
      hintEl.textContent = parts.join(' | ') || '可点击切换当前推荐的类目/type_id';
    } else {
      hintEl.textContent = '点击 AI 生成后显示，可直接切换当前 type_id';
    }
  }

  if (!candidates.length) {
    const empty = document.createElement('div');
    empty.className = 'draft-category-candidate-empty';
    empty.textContent = '当前没有候选类目。点击“AI 生成”后会显示推荐候选，便于人工改选。';
    listEl.appendChild(empty);
    return;
  }

  const textsToTranslate = [];
  candidates.forEach((candidate) => {
    if (candidate?.typeName && !candidate?.typeNameZh) textsToTranslate.push(candidate.typeName);
    const pathRu = String(candidate?.categoryPathRu || '').trim();
    if (pathRu) {
      pathRu.split('/').map((x) => x.trim()).filter(Boolean).forEach((x) => textsToTranslate.push(x));
    }
  });
  queueTranslations(textsToTranslate);

  candidates.forEach((candidate) => {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'draft-category-candidate-item';
    const isActive = Number(candidate.descriptionCategoryId || 0) === selectedCategoryId
      && Number(candidate.typeId || 0) === selectedTypeId;
    if (isActive) btn.classList.add('is-active');
    btn.addEventListener('click', () => {
      applyDraftCategoryCandidate(candidate).catch((err) => setEditorStatus(`切换候选类目失败: ${err.message}`));
    });

    const badges = document.createElement('div');
    badges.className = 'draft-category-candidate-badges';
    const typeBadge = document.createElement('span');
    typeBadge.className = 'draft-category-candidate-badge';
    typeBadge.textContent = `type_id ${candidate.typeId}`;
    badges.appendChild(typeBadge);
    if (candidate.score > 0) {
      const scoreBadge = document.createElement('span');
      scoreBadge.className = 'draft-category-candidate-badge';
      scoreBadge.textContent = `score ${candidate.score.toFixed(2)}`;
      badges.appendChild(scoreBadge);
    }
    if (isActive) {
      const activeBadge = document.createElement('span');
      activeBadge.className = 'draft-category-candidate-badge';
      activeBadge.textContent = '当前使用';
      badges.appendChild(activeBadge);
    }

    const name = document.createElement('div');
    name.className = 'draft-category-candidate-name';
    name.textContent = candidate.typeNameZh || getLocalizedText(candidate.typeName || '') || candidate.typeName || `type_id ${candidate.typeId}`;

    const path = document.createElement('div');
    path.className = 'draft-category-candidate-path';
    const pathRu = String(candidate.categoryPathRu || '').trim();
    const localizedPath = pathRu
      ? pathRu.split('/').map((x) => getLocalizedText(String(x || '').trim())).filter(Boolean).join(' / ')
      : '';
    const pathZh = candidate.categoryPathZh || localizedPath;
    const pathFallback = pathRu && pathZh && pathRu !== pathZh
      ? `${pathZh}\n${pathRu}`
      : (pathZh || pathRu);
    path.textContent = pathFallback || `description_category_id ${candidate.descriptionCategoryId}`;

    btn.append(badges, name, path);
    listEl.appendChild(btn);
  });
}

function renderCategoryTreeLevel(nodes, level, selectedPath, selectedId, selectedTypeId) {
  const ul = document.createElement('ul');
  ul.className = 'category-tree-level';
  ul.dataset.level = String(level);
  const namesToTranslate = [];

  nodes.forEach((node) => {
    const id = getCategoryNodeId(node);
    if (id == null) return;
    const idText = String(id);
    const rawChildren = getCategoryNodeChildren(node);
    const children = getCategoryChildrenOnly(node);
    const typeChildren = getTypeChildren(rawChildren);
    const hasRawChildren = Array.isArray(rawChildren) && rawChildren.length > 0;
    const hasCategoryChildren = children.length > 0;
    const hasTypeChildren = typeChildren.length > 0;
    const hasChildren = hasCategoryChildren || hasTypeChildren || hasRawChildren;
    const expandedState = state.categoryExpanded[idText];
    const isExpanded = hasChildren
      && (typeof expandedState === 'boolean'
        ? expandedState
        : selectedPath.map(String).includes(idText));
    const isSelectedLeaf = !hasRawChildren && selectedId != null && String(selectedId) === idText;

    const li = document.createElement('li');
    li.className = 'category-tree-node';

    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'category-node-btn';
    if (hasChildren) btn.classList.add('branch');
    if (isExpanded) btn.classList.add('expanded');
    if (isSelectedLeaf) btn.classList.add('selected');
    const rawName = getCategoryNodeName(node) || idText;
    namesToTranslate.push(rawName);
    btn.textContent = getLocalizedText(rawName);
    btn.addEventListener('click', (event) => {
      event.stopPropagation();
      onCategoryNodeClick(node);
    });

    li.appendChild(btn);
    if (hasChildren && isExpanded) {
      if (hasCategoryChildren) {
        li.appendChild(renderCategoryTreeLevel(children, level + 1, selectedPath, selectedId, selectedTypeId));
      } else if (hasTypeChildren) {
        li.appendChild(renderTypeTreeLevel(typeChildren, level + 1, selectedTypeId, node, selectedPath));
      }
    }
    ul.appendChild(li);
  });
  queueTranslations(namesToTranslate);

  return ul;
}

function onCategoryNodeClick(node) {
  const id = getCategoryNodeId(node);
  if (id == null) return;
  const idText = String(id);
  const categories = filterCategoryNodes(normalizeCategoryList(state.categoryTree));
  const rawChildren = getCategoryNodeChildren(node);
  const children = getCategoryChildrenOnly(node);
  if (Array.isArray(rawChildren) && rawChildren.length > 0) {
    state.categoryExpanded[idText] = !state.categoryExpanded[idText];
    const currentSelectedId = editorEl('draftFieldCategoryId').value || null;
    const currentTypeId = editorEl('draftFieldTypeId').value || null;
    renderCategorySelects(state.categoryTree, currentSelectedId, currentTypeId);
    return;
  }

  editorEl('draftFieldCategoryId').value = idText;
  const names = findCategoryPathNames(categories, idText);
  queueTranslations(names);
  const localizedNames = names.map((x) => getLocalizedText(x));
  const selectedLabel = editorEl('draftCategorySelected');
  const displayInput = editorEl('draftCategoryDisplay');
  if (selectedLabel) {
    selectedLabel.textContent = `description_category_id: ${idText}`;
  }
  if (displayInput) {
    displayInput.value = localizedNames.join(' / ') || idText;
  }
  editorEl('draftFieldTypeId').value = '';
  state.categoryPanelOpen = false;
  renderCategorySelects(state.categoryTree, idText, null);
  triggerCategoryAttrAutoLoad().catch(() => {});
}

function renderTypeTreeLevel(typeNodes, level, selectedTypeId, parentCategoryNode, parentPath) {
  const ul = document.createElement('ul');
  ul.className = 'category-tree-level';
  ul.dataset.level = String(level);
  const namesToTranslate = [];

  typeNodes.forEach((typeNode) => {
    const typeId = getTypeNodeId(typeNode);
    if (typeId == null) return;
    const typeIdText = String(typeId);

    const li = document.createElement('li');
    li.className = 'category-tree-node';

    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'category-node-btn selected-type';
    if (selectedTypeId != null && String(selectedTypeId) === typeIdText) {
      btn.classList.add('selected');
    }
    const rawTypeName = getTypeNodeName(typeNode) || typeIdText;
    namesToTranslate.push(rawTypeName);
    btn.textContent = getLocalizedText(rawTypeName);
    btn.addEventListener('click', (event) => {
      event.stopPropagation();
      onTypeNodeClick(parentCategoryNode, typeNode, parentPath);
    });

    li.appendChild(btn);
    ul.appendChild(li);
  });
  queueTranslations(namesToTranslate);

  return ul;
}

function onTypeNodeClick(categoryNode, typeNode, parentPath) {
  const categoryId = getCategoryNodeId(categoryNode);
  const typeId = getTypeNodeId(typeNode);
  if (categoryId == null || typeId == null) return;
  const categoryIdText = String(categoryId);
  const typeIdText = String(typeId);
  const typeName = getTypeNodeName(typeNode) || '';

  editorEl('draftFieldCategoryId').value = categoryIdText;
  editorEl('draftFieldTypeId').value = typeIdText;

  const categories = filterCategoryNodes(normalizeCategoryList(state.categoryTree));
  const names = findCategoryPathNames(categories, categoryIdText);
  const fullPathNames = [...names, typeName].filter(Boolean);
  queueTranslations([...names, typeName]);
  const fullPath = [...fullPathNames.map((x) => getLocalizedText(x))]
    .filter(Boolean)
    .join(' / ');
  const selectedLabel = editorEl('draftCategorySelected');
  const displayInput = editorEl('draftCategoryDisplay');
  if (selectedLabel) selectedLabel.textContent = `type_id: ${typeIdText}`;
  if (displayInput) displayInput.value = fullPath || names.map((x) => getLocalizedText(x)).join(' / ');

  state.categoryPanelOpen = false;
  renderCategorySelects(state.categoryTree, categoryIdText, typeIdText);
  triggerCategoryAttrAutoLoad().catch(() => {});
}

async function triggerCategoryAttrAutoLoad() {
  const categoryId = Number(editorEl('draftFieldCategoryId')?.value || 0);
  const typeId = Number(editorEl('draftFieldTypeId')?.value || 0);
  if (!categoryId || !typeId) return;
  const seq = ++categoryAttrAutoloadSeq;
  setEditorStatus('正在加载类目属性...');
  const items = await loadDraftAttributeCatalog({
    silent: true,
    includeValues: true
  });
  if (seq !== categoryAttrAutoloadSeq) return;
  const count = Array.isArray(items) ? items.length : 0;
  setEditorStatus(`已加载类目属性 ${count} 项`);
}

function findCategoryPath(list, targetId, path = []) {
  for (const node of list) {
    const id = getCategoryNodeId(node);
    if (id != null && String(id) === String(targetId)) {
      return [...path, id];
    }
    const children = getCategoryChildrenOnly(node);
    if (children.length) {
      const found = findCategoryPath(children, targetId, [...path, id]);
      if (found.length) return found;
    }
  }
  return [];
}

function findCategoryPathNames(list, targetId, path = []) {
  for (const node of list) {
    const id = getCategoryNodeId(node);
    const name = getCategoryNodeName(node);
    const nextPath = [...path, name || String(id || '')];
    if (id != null && String(id) === String(targetId)) {
      return nextPath;
    }
    const children = getCategoryChildrenOnly(node);
    if (children.length) {
      const found = findCategoryPathNames(children, targetId, nextPath);
      if (found.length) return found;
    }
  }
  return [];
}

function parseTagsInput(text) {
  return String(text || '')
    .split(/[#，,、|/;；\n\t ]+/)
    .map((x) => x.trim())
    .filter(Boolean);
}

let draftImages = [];
let draftRichImages = [];
let draftAutoAttributes = [];
let draftAttributeCatalog = [];
let draftCategoryCandidates = [];
let draftCategoryRecommendMeta = null;
let globalDefaultValueMap = new Map();
let scopedDefaultValueMap = new Map();
let savingGlobalDefaultRules = false;
let defaultRuleExpanded = false;
let richContentExpanded = false;
let attrFieldsExpanded = true;
const AUTO_TRANSLATE_CATEGORY_ATTR_ZH = false;
const HIDDEN_ATTR_IDS = new Set([23171, 11254]);
const ATTRIBUTE_ZH_FALLBACK_BY_ID = Object.freeze({
  85: '品牌',
  4180: '名称',
  4191: '摘要',
  4298: '俄罗斯尺码',
  4382: '尺寸（毫米）',
  4383: '商品重量（克）',
  4384: '配置',
  4385: '保修期限',
  4386: '包装',
  4389: '生产国',
  4967: '材质',
  5289: '镶嵌物',
  5292: '镶嵌类型',
  5308: '锁具类型',
  5309: '材质',
  8229: '类型',
  8789: 'PDF文件名',
  8790: 'PDF文档',
  9024: '卖家代码',
  9048: '型号名称',
  9070: '18+标识',
  9163: '性别',
  9390: '目标受众',
  9661: '单包装数量',
  9725: '系列',
  9912: '设计',
  9917: '主题',
  9998: '闭合方式',
  10016: '装饰风格',
  10017: '耳环款式',
  10096: '商品颜色',
  10097: '颜色名称',
  11254: '富内容 JSON',
  11364: '涂层',
  11650: '原厂包装数量',
  21837: 'Ozon视频：标题',
  21841: 'Ozon视频：链接',
  21845: 'Ozon视频封面：链接',
  22232: '欧亚经济联盟海关编码',
  22273: 'Ozon视频：视频中商品',
  22390: '合并至相似商品',
  23171: '话题标签',
  23249: '统一计量单位商品数量',
  23323: '配件种类',
  9160: '鞋垫长度（厘米）'
});
let categoryAttrAutoloadSeq = 0;
let draftAutoSaveTimer = 0;
let draftEditorHydrating = false;

function normalizeAttributeId(attr) {
  const id = Number(attr?.id ?? attr?.attribute_id ?? 0);
  return Number.isFinite(id) && id > 0 ? id : 0;
}

function hasAttributeValue(attr) {
  const values = Array.isArray(attr?.values) ? attr.values : [];
  return values.some((v) => {
    const value = String(v?.value ?? '').trim();
    const dictId = Number(v?.dictionary_value_id ?? 0);
    return !!value || dictId > 0;
  });
}

function parseDefaultValueMapText(text) {
  const map = new Map();
  const raw = String(text || '').trim();
  if (!raw) return map;
  if (raw.startsWith('{') && raw.endsWith('}')) {
    try {
      const obj = JSON.parse(raw);
      if (obj && typeof obj === 'object' && !Array.isArray(obj)) {
        Object.entries(obj).forEach(([k, v]) => {
          const id = Number(String(k || '').trim());
          if (!Number.isFinite(id) || id <= 0) return;
          map.set(id, String(v ?? '').trim());
        });
        return map;
      }
    } catch {
      // fallback to line parser
    }
  }
  raw
    .replace(/\r/g, '')
    .split('\n')
    .map((x) => x.trim())
    .filter(Boolean)
    .forEach((line) => {
      let idx = line.indexOf('=');
      if (idx <= 0) idx = line.indexOf(':');
      if (idx <= 0) idx = line.indexOf('：');
      if (idx <= 0) return;
      const id = Number(line.slice(0, idx).trim());
      if (!Number.isFinite(id) || id <= 0) return;
      map.set(id, line.slice(idx + 1).trim());
    });
  return map;
}

function normalizeDefaultValueMapText(map) {
  return Array.from(map.entries())
    .sort((a, b) => a[0] - b[0])
    .map(([id, value]) => `${id}=${String(value ?? '').trim()}`)
    .join('\n');
}

function parseScopedDefaultValueMapText(text) {
  const map = new Map();
  const raw = String(text || '').trim();
  if (!raw) return map;
  raw
    .replace(/\r/g, '')
    .split('\n')
    .map((x) => x.trim())
    .filter(Boolean)
    .forEach((line) => {
      let idx = line.indexOf('=');
      if (idx <= 0) idx = line.indexOf(':');
      if (idx <= 0) idx = line.indexOf('：');
      if (idx <= 0) return;
      const key = line.slice(0, idx).trim();
      const value = line.slice(idx + 1).trim();
      const [typeText, attrText] = key.split(/[|:,]/).map((x) => x.trim());
      const typeId = Number(typeText || 0);
      const attrId = Number(attrText || 0);
      if (!typeId || !attrId) return;
      map.set(`${typeId}:${attrId}`, value);
    });
  return map;
}

function normalizeScopedDefaultValueMapText(map) {
  return Array.from(map.entries())
    .sort((a, b) => String(a[0]).localeCompare(String(b[0])))
    .map(([key, value]) => `${key}=${String(value ?? '').trim()}`)
    .join('\n');
}

function buildCombinedDefaultRuleText() {
  const globalText = normalizeDefaultValueMapText(globalDefaultValueMap).trim();
  const scopedText = normalizeScopedDefaultValueMapText(scopedDefaultValueMap).trim();
  if (globalText && scopedText) return `${globalText}\n${scopedText}`;
  return globalText || scopedText || '';
}

function getScopedDefaultMapKey(typeId, attrId) {
  const t = Number(typeId || 0);
  const a = Number(attrId || 0);
  if (!t || !a) return '';
  return `${t}:${a}`;
}

function getAttributeZhNameById(attrId) {
  const id = Number(attrId || 0);
  if (!id) return '';
  const fromCatalog = (Array.isArray(draftAttributeCatalog) ? draftAttributeCatalog : [])
    .find((x) => Number(x?.id || 0) === id);
  const zhFromCatalog = String(fromCatalog?.nameZh || '').trim();
  if (zhFromCatalog && hasChineseText(zhFromCatalog)) return zhFromCatalog;
  const ruFromCatalog = String(fromCatalog?.name || '').trim();
  if (ruFromCatalog) {
    const localized = getLocalizedText(ruFromCatalog);
    if (localized && hasChineseText(localized)) return localized;
  }
  return String(ATTRIBUTE_ZH_FALLBACK_BY_ID[id] || '').trim();
}

function renderBlockedIdsUi() {
  const list = el('defaultValueMapList');
  if (list) {
    list.innerHTML = '';
    const entries = [];
    Array.from(globalDefaultValueMap.entries())
      .sort((a, b) => a[0] - b[0])
      .forEach(([id, value]) => entries.push({ scope: 'global', typeId: 0, attrId: id, value }));
    Array.from(scopedDefaultValueMap.entries())
      .sort((a, b) => String(a[0]).localeCompare(String(b[0])))
      .forEach(([key, value]) => {
        const [typeText, attrText] = String(key).split(':');
        const typeId = Number(typeText || 0);
        const attrId = Number(attrText || 0);
        if (!typeId || !attrId) return;
        entries.push({ scope: 'type', typeId, attrId, value });
      });
    if (!entries.length) {
      list.textContent = '暂无规则';
    } else {
      entries.forEach((entry) => {
        const row = document.createElement('div');
        row.className = 'default-rule-row';
        row.dataset.scope = entry.scope;
        row.dataset.typeId = String(entry.typeId || '');
        row.dataset.attrId = String(entry.attrId);

        const idNode = document.createElement('span');
        idNode.className = 'default-rule-id';
        const zhName = getAttributeZhNameById(entry.attrId);
        idNode.textContent = entry.scope === 'type'
          ? `Type#${entry.typeId} · ${zhName || '属性'} #${entry.attrId}`
          : `全局 · ${zhName || '属性'} #${entry.attrId}`;

        const valueNode = document.createElement('span');
        valueNode.className = 'default-rule-value';
        const ruleValue = String(entry.value ?? '').trim();
        valueNode.textContent = ruleValue || '(空值-跳过)';
        valueNode.title = valueNode.textContent;

        const delBtn = document.createElement('button');
        delBtn.type = 'button';
        delBtn.className = 'default-rule-remove';
        delBtn.dataset.scope = entry.scope;
        delBtn.dataset.typeId = String(entry.typeId || '');
        delBtn.dataset.attrId = String(entry.attrId);
        delBtn.title = '删除规则';
        delBtn.textContent = '×';

        row.append(idNode, valueNode, delBtn);
        list.appendChild(row);
      });
    }
  }
  const draftInput = editorEl('draftBlockedAttrIdsView');
  const total = globalDefaultValueMap.size + scopedDefaultValueMap.size;
  if (draftInput) draftInput.value = total ? `已配置 ${total} 条` : '';
  const summary = el('defaultRuleSummary');
  if (summary) summary.textContent = `已配置 ${total} 条`;
  updateDefaultRuleCollapseUi();
}

function updateDefaultRuleCollapseUi() {
  const content = el('defaultRuleContent');
  const btn = el('defaultRuleToggleBtn');
  if (content) {
    content.classList.toggle('is-collapsed', !defaultRuleExpanded);
  }
  if (btn) {
    btn.textContent = defaultRuleExpanded ? '收起' : '详情';
  }
}

function updateRichContentCollapseUi() {
  const content = editorEl('draftRichContentCollapse');
  const btn = editorEl('draftRichContentToggleBtn');
  if (content) {
    content.classList.toggle('is-collapsed', !richContentExpanded);
  }
  if (btn) {
    btn.textContent = richContentExpanded ? '▾' : '▸';
    btn.setAttribute('aria-label', richContentExpanded ? '折叠富内容 JSON' : '展开富内容 JSON');
    btn.title = richContentExpanded ? '折叠富内容 JSON' : '展开富内容 JSON';
  }
}

function updateAttrFieldsCollapseUi() {
  const content = editorEl('draftAttrFieldsCollapse');
  const btn = editorEl('draftAttrFieldsToggleBtn');
  if (content) {
    content.classList.toggle('is-collapsed', !attrFieldsExpanded);
  }
  if (btn) {
    btn.textContent = attrFieldsExpanded ? '▾' : '▸';
    btn.setAttribute('aria-label', attrFieldsExpanded ? '折叠属性清单' : '展开属性清单');
    btn.title = attrFieldsExpanded ? '折叠属性清单' : '展开属性清单';
  }
}

function getCurrentDraftTypeId() {
  return Number(editorEl('draftFieldTypeId')?.value || 0);
}

function getEffectiveDefaultValueForAttr(attrId, typeId = 0) {
  const id = Number(attrId || 0);
  if (!id) return null;
  const scopedKey = getScopedDefaultMapKey(typeId, id);
  if (scopedKey && scopedDefaultValueMap.has(scopedKey)) {
    return String(scopedDefaultValueMap.get(scopedKey) ?? '').trim();
  }
  if (globalDefaultValueMap.has(id)) {
    return String(globalDefaultValueMap.get(id) ?? '').trim();
  }
  return null;
}

async function addOrUpdateGlobalDefaultRule(attrId, rawValue, scope = 'global', typeId = 0) {
  const id = Number(attrId || 0);
  if (!id) throw new Error('attribute_id_invalid');
  const value = String(rawValue ?? '').trim();
  if (scope === 'type') {
    const scopedKey = getScopedDefaultMapKey(typeId, id);
    if (!scopedKey) throw new Error('type_id_invalid');
    scopedDefaultValueMap.set(scopedKey, value);
  } else {
    globalDefaultValueMap.set(id, value);
  }
  await saveBlockedAttributeSettings();
}

async function removeGlobalDefaultRule(attrId, scope = 'global', typeId = 0) {
  const id = Number(attrId || 0);
  if (!id) return;
  if (scope === 'type') {
    const key = getScopedDefaultMapKey(typeId, id);
    if (!key || !scopedDefaultValueMap.has(key)) return;
    scopedDefaultValueMap.delete(key);
  } else {
    if (!globalDefaultValueMap.has(id)) return;
    globalDefaultValueMap.delete(id);
  }
  await saveBlockedAttributeSettings();
}

function applyBlockedAndEmptyFilter(attrs, removeEmpty = true) {
  const list = Array.isArray(attrs) ? attrs : [];
  const output = [];
  list.forEach((attr) => {
    const id = normalizeAttributeId(attr);
    if (!id) return;
    const values = Array.isArray(attr?.values) ? attr.values : [];
    const cleanedValues = values
      .map((v) => ({
        value: String(v?.value ?? '').trim(),
        dictionary_value_id: Number(v?.dictionary_value_id ?? 0) || undefined
      }))
      .filter((v) => v.value || v.dictionary_value_id);
    if (removeEmpty && !cleanedValues.length) return;
    output.push({ id, values: cleanedValues });
  });
  return output;
}

function applyGlobalDefaultVisibilityRules(attrs) {
  const typeId = getCurrentDraftTypeId();
  const list = Array.isArray(attrs) ? JSON.parse(JSON.stringify(attrs)) : [];
  return list.filter((attr) => {
    const id = normalizeAttributeId(attr);
    if (!id) return false;
    const value = getEffectiveDefaultValueForAttr(id, typeId);
    if (value === null) return true;
    return !!value;
  });
}

function hasDefaultRuleForAttr(attrId, typeId = 0) {
  return getEffectiveDefaultValueForAttr(attrId, typeId) !== null;
}

function mergeAttributesById(baseAttrs, incomingAttrs) {
  const merged = Array.isArray(baseAttrs) ? JSON.parse(JSON.stringify(baseAttrs)) : [];
  const indexMap = new Map();
  merged.forEach((a, i) => {
    const id = normalizeAttributeId(a);
    if (id > 0) indexMap.set(id, i);
  });
  (Array.isArray(incomingAttrs) ? incomingAttrs : []).forEach((a) => {
    const id = normalizeAttributeId(a);
    if (id <= 0) return;
    const item = JSON.parse(JSON.stringify(a));
    if (indexMap.has(id)) {
      merged[indexMap.get(id)] = item;
    } else {
      indexMap.set(id, merged.length);
      merged.push(item);
    }
  });
  return merged;
}

function getAttributeFirstValue(attr) {
  const values = Array.isArray(attr?.values) ? attr.values : [];
  if (!values.length) return { value: '', dictionaryValueId: '' };
  const v = values[0] || {};
  return {
    value: String(v.value ?? '').trim(),
    dictionaryValueId: String(v.dictionary_value_id ?? '').trim()
  };
}

function getAttributeValues(attr) {
  return (Array.isArray(attr?.values) ? attr.values : [])
    .map((v) => ({
      value: String(v?.value ?? '').trim(),
      dictionaryValueId: String(v?.dictionary_value_id ?? '').trim()
    }))
    .filter((x) => x.value || x.dictionaryValueId);
}

function renderDraftAttributeFields(catalogItems, currentAttrs) {
  const container = editorEl('draftAttrFields');
  if (!container) return;
  const currentTypeId = getCurrentDraftTypeId();
  const attrs = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(currentAttrs, false));
  let items = (Array.isArray(catalogItems) ? catalogItems : []).filter((x) => !HIDDEN_ATTR_IDS.has(Number(x?.id || 0)));
  if (!items.length && attrs.length) {
    items = attrs
      .map((attr) => {
        const id = normalizeAttributeId(attr);
        if (!id) return null;
        const zhName = getAttributeZhNameById(id);
        return {
          id,
          name: zhName || `Attribute ${id}`,
          nameZh: zhName || '',
          isRequired: false,
          isCollection: (Array.isArray(attr?.values) ? attr.values : []).length > 1,
          isDictionary: false,
          values: []
        };
      })
      .filter((x) => x && !HIDDEN_ATTR_IDS.has(Number(x?.id || 0)));
  }
  container.innerHTML = '';
  if (!items.length) {
    container.textContent = '暂无可编辑属性';
    return;
  }

  const currentMap = new Map();
  attrs.forEach((a) => {
    const id = normalizeAttributeId(a);
    if (id > 0) currentMap.set(id, a);
  });

  const renderName = (item) => {
    const attrId = Number(item?.id || 0);
    const zh = String(item?.nameZh || '').trim();
    if (zh && hasChineseText(zh)) return zh;
    if (attrId > 0 && ATTRIBUTE_ZH_FALLBACK_BY_ID[attrId]) return ATTRIBUTE_ZH_FALLBACK_BY_ID[attrId];
    return getLocalizedText(item?.name || '');
  };
  queueTranslations(items.filter((x) => !String(x?.nameZh || '').trim()).map((x) => x?.name || ''));

  items.forEach((item) => {
    const id = Number(item?.id || 0);
    if (!id) return;
    const current = currentMap.get(id) || {};
    const configuredDefault = getEffectiveDefaultValueForAttr(id, currentTypeId);
    if (configuredDefault !== null && !configuredDefault) return;
    const row = document.createElement('div');
    row.className = 'attr-field-row';

    const head = document.createElement('div');
    head.className = 'attr-field-head';
    const name = document.createElement('span');
    name.textContent = renderName(item) || `属性 ${id}`;
    const idText = document.createElement('span');
    idText.className = 'attr-field-id';
    idText.textContent = `#${id}`;
    head.append(name, idText);
    if (item?.isRequired) {
      const required = document.createElement('span');
      required.className = 'attr-required';
      required.textContent = '必填';
      head.appendChild(required);
    }

    const first = getAttributeFirstValue(current);
    const currentValues = getAttributeValues(current);
    if (configuredDefault !== null && !first.value) {
      first.value = configuredDefault;
    }
    const options = Array.isArray(item?.values) ? item.values : [];
    const hasOptions = options.length > 0;
    const isDictionary = !!item?.isDictionary && hasOptions;

    const inputWrap = document.createElement('div');
    inputWrap.className = 'attr-field-input-wrap';
    const zhPreview = document.createElement('div');
    zhPreview.className = 'attr-field-zh';
    zhPreview.textContent = '-';
    const addDefaultBtn = document.createElement('button');
    addDefaultBtn.type = 'button';
    addDefaultBtn.className = 'ghost attr-default-add-btn';
    addDefaultBtn.textContent = '设默认';
    addDefaultBtn.title = '将当前值加入默认规则（可选全局/仅当前类目）';
    addDefaultBtn.hidden = true;
    const addDefaultAction = document.createElement('div');
    addDefaultAction.className = 'attr-default-action';
    const scopeMenu = document.createElement('div');
    scopeMenu.className = 'attr-default-scope-menu';
    scopeMenu.style.display = 'none';
    const scopeGlobalBtn = document.createElement('button');
    scopeGlobalBtn.type = 'button';
    scopeGlobalBtn.className = 'ghost attr-default-scope-btn';
    scopeGlobalBtn.dataset.scope = 'global';
    scopeGlobalBtn.textContent = '保存为全局';
    const scopeTypeBtn = document.createElement('button');
    scopeTypeBtn.type = 'button';
    scopeTypeBtn.className = 'ghost attr-default-scope-btn';
    scopeTypeBtn.dataset.scope = 'type';
    scopeTypeBtn.textContent = currentTypeId > 0 ? `仅当前类目 Type ${currentTypeId}` : '仅当前类目';
    scopeTypeBtn.disabled = currentTypeId <= 0;
    scopeMenu.append(scopeGlobalBtn, scopeTypeBtn);
    addDefaultAction.append(addDefaultBtn, scopeMenu);

    const setPreviewByText = (text) => {
      const raw = String(text || '').trim();
      if (!raw) {
        zhPreview.textContent = '-';
        return;
      }
      const parts = raw
        .split(/[#\n]/)
        .map((x) => String(x || '').trim())
        .filter(Boolean);
      if (!parts.length) {
        zhPreview.textContent = '-';
        return;
      }
      queueTranslations(parts);
      queuePreviewTranslations(parts);
      const localized = parts.map((x) => getLocalizedText(x)).filter(Boolean);
      zhPreview.textContent = localized.join('#') || '-';
    };

    const input = document.createElement(item?.isCollection ? 'textarea' : 'input');
    input.className = 'attr-editor-input';
    input.dataset.attrId = String(id);
    input.dataset.mode = isDictionary ? 'dictionary' : 'text';
    if (item?.isCollection) {
      input.rows = 2;
      input.placeholder = '多值可用 # 分隔';
    } else {
      input.type = 'text';
    }

    const initialValueParts = currentValues.map((x) => x.value).filter(Boolean);
    if (!initialValueParts.length && first.value) initialValueParts.push(first.value);
    if (!initialValueParts.length && configuredDefault) initialValueParts.push(configuredDefault);
    const updateAddDefaultBtn = () => {
      const raw = String(input.value || '').trim();
      addDefaultBtn.hidden = false;
      addDefaultBtn.disabled = savingGlobalDefaultRules;
      addDefaultBtn.title = raw
        ? '将当前值加入默认规则（可选全局/仅当前类目）'
        : '将当前属性保存为空默认值（AI 生成会跳过）';
    };

    input.value = initialValueParts.join('#');
    input.addEventListener('input', () => {
      setPreviewByText(input.value);
      updateAddDefaultBtn();
    });
    setPreviewByText(input.value);
    updateAddDefaultBtn();
    const submitDefaultRule = async (scope) => {
      const raw = String(input.value || '').trim();
      try {
        addDefaultBtn.disabled = true;
        await addOrUpdateGlobalDefaultRule(id, raw, scope, currentTypeId);
        setEditorStatus(scope === 'type'
          ? `已将属性 #${id} 当前值加入 Type ${currentTypeId} 默认规则`
          : `已将属性 #${id} 当前值加入全局默认规则`);
      } catch (err) {
        setEditorStatus(`加入默认规则失败: ${err.message}`);
      } finally {
        scopeMenu.style.display = 'none';
        if (activeDefaultScopeMenu === scopeMenu) activeDefaultScopeMenu = null;
        updateAddDefaultBtn();
      }
    };
    addDefaultBtn.addEventListener('click', (event) => {
      event.stopPropagation();
      if (scopeMenu.style.display === 'flex') {
        scopeMenu.style.display = 'none';
        if (activeDefaultScopeMenu === scopeMenu) activeDefaultScopeMenu = null;
        return;
      }
      if (activeDefaultScopeMenu && activeDefaultScopeMenu !== scopeMenu) {
        activeDefaultScopeMenu.style.display = 'none';
      }
      scopeMenu.style.display = 'flex';
      activeDefaultScopeMenu = scopeMenu;
    });
    scopeMenu.addEventListener('click', (event) => {
      event.stopPropagation();
    });
    scopeGlobalBtn.addEventListener('click', () => {
      submitDefaultRule('global').catch(() => {});
    });
    scopeTypeBtn.addEventListener('click', () => {
      if (scopeTypeBtn.disabled) return;
      submitDefaultRule('type').catch(() => {});
    });
    inputWrap.append(input, zhPreview, addDefaultAction);

    row.append(head, inputWrap);

    const optionWrap = document.createElement('div');
    optionWrap.className = 'attr-option-list';
    optionWrap.style.display = 'none';

    const syncInputByChecked = () => {
      const selected = Array.from(optionWrap.querySelectorAll('input[type="checkbox"]:checked'))
        .map((cb) => String(cb.dataset.value || '').trim())
        .filter(Boolean);
      input.value = selected.join('#');
      setPreviewByText(input.value);
      updateAddDefaultBtn();
    };

    const renderOptionCheckboxes = (optionList) => {
      optionWrap.innerHTML = '';
      const optionTexts = (Array.isArray(optionList) ? optionList : [])
        .filter((x) => !String(x?.zh || '').trim())
        .map((x) => String(x?.value || '').trim())
        .filter(Boolean);
      if (optionTexts.length) queueTranslations(optionTexts);
      const selectedKeySet = new Set(
        currentValues.flatMap((x) => [
          x.dictionaryValueId ? `id:${x.dictionaryValueId}` : '',
          x.value ? `txt:${x.value}` : ''
        ]).filter(Boolean)
      );
      const currentTextSet = new Set(input.value.split(/[#\n]/).map((x) => x.trim()).filter(Boolean));
      (Array.isArray(optionList) ? optionList : []).forEach((opt) => {
        const optId = String(opt?.id ?? '').trim();
        const optText = String(opt?.value ?? '').trim();
        if (!optText) return;
        const label = document.createElement('label');
        label.className = 'attr-option-item';
        const checkbox = document.createElement('input');
        checkbox.type = 'checkbox';
        checkbox.className = 'attr-option-check';
        checkbox.dataset.attrId = String(id);
        checkbox.dataset.value = optText;
        if (optId) checkbox.dataset.dictionaryValueId = optId;
        const keyById = optId ? `id:${optId}` : '';
        const keyByText = `txt:${optText}`;
        if (selectedKeySet.has(keyById) || selectedKeySet.has(keyByText) || currentTextSet.has(optText)) {
          checkbox.checked = true;
        }
        checkbox.addEventListener('change', syncInputByChecked);
        const text = document.createElement('span');
        const optZh = String(opt?.zh || '').trim();
        const localized = (optZh && hasChineseText(optZh)) ? optZh : getLocalizedText(optText);
        text.textContent = optId ? `${localized} (${optId})` : localized;
        text.title = optText;
        label.append(checkbox, text);
        optionWrap.appendChild(label);
      });
      if (Array.from(optionWrap.querySelectorAll('input:checked')).length) {
        syncInputByChecked();
      }
    };

    const ensureOptionValuesLoaded = async () => {
      const hasLoaded = optionWrap.dataset.loaded === '1';
      const isLoading = optionWrap.dataset.loading === '1';
      if (hasLoaded || isLoading) return;
      const localValues = Array.isArray(item?.values) ? item.values.filter((x) => String(x?.value || '').trim()) : [];
      if (localValues.length) {
        renderOptionCheckboxes(localValues);
        optionWrap.dataset.loaded = '1';
        return;
      }
      optionWrap.dataset.loading = '1';
      try {
        const categoryId = Number(editorEl('draftFieldCategoryId')?.value || 0);
        const typeId = Number(editorEl('draftFieldTypeId')?.value || 0);
        if (!categoryId) return;
        const data = await apiRequest('/api/ozon/catalog/resolver/options', {
          method: 'POST',
          body: {
            categoryId,
            typeId: typeId || null,
            attributeId: Number(id),
            forceRefresh: false
          }
        });
        const correctedCategoryId = Number(data?.categoryId || 0);
        const correctedTypeId = Number(data?.typeId || 0);
        if (data?.corrected && correctedCategoryId > 0 && correctedTypeId > 0) {
          editorEl('draftFieldCategoryId').value = String(correctedCategoryId);
          editorEl('draftFieldTypeId').value = String(correctedTypeId);
          if (state.categoryTree) {
            renderCategorySelects(state.categoryTree, String(correctedCategoryId), String(correctedTypeId));
          }
        }
        const remoteValues = Array.isArray(data?.values) ? data.values : [];
        if (remoteValues.length) {
          item.values = remoteValues;
          renderOptionCheckboxes(remoteValues);
        }
        optionWrap.dataset.loaded = '1';
      } catch {
        // keep empty silently
      } finally {
        optionWrap.dataset.loading = '0';
      }
    };

    let optionHideTimer = 0;
    let pointerInsideRow = false;
    const clearOptionHideTimer = () => {
      if (optionHideTimer) {
        clearTimeout(optionHideTimer);
        optionHideTimer = 0;
      }
    };
    const setOptionsVisible = (visible) => {
      clearOptionHideTimer();
      if (!visible) {
        optionWrap.style.display = 'none';
        if (activeAttrOptionRow === row) activeAttrOptionRow = null;
        return;
      }
      const hasAny = optionWrap.childNodes.length > 0;
      optionWrap.style.display = hasAny ? 'flex' : 'none';
      if (hasAny) {
        if (activeAttrOptionRow && activeAttrOptionRow !== row) {
          const prevWrap = activeAttrOptionRow.querySelector('.attr-option-list');
          if (prevWrap) prevWrap.style.display = 'none';
        }
        activeAttrOptionRow = row;
      }
    };
    const scheduleHideOptions = (delay = 420) => {
      clearOptionHideTimer();
      optionHideTimer = setTimeout(() => {
        const hasFocusInside = row.contains(document.activeElement);
        if (pointerInsideRow || hasFocusInside) return;
        setOptionsVisible(false);
      }, delay);
    };

    const onFocusOpen = () => {
      clearOptionHideTimer();
      ensureOptionValuesLoaded().then(() => setOptionsVisible(true));
    };

    const onInputClickToggle = (event) => {
      event.stopPropagation();
      const isVisible = optionWrap.style.display !== 'none';
      if (activeAttrOptionRow === row && isVisible) {
        event.preventDefault();
        setOptionsVisible(false);
        return;
      }
      onFocusOpen();
    };

    if (hasOptions) {
      renderOptionCheckboxes(options);
      row.appendChild(optionWrap);
      input.addEventListener('click', onInputClickToggle);
      optionWrap.addEventListener('mousedown', (event) => {
        event.stopPropagation();
        setOptionsVisible(true);
      });
      optionWrap.addEventListener('click', (event) => {
        event.stopPropagation();
        setOptionsVisible(true);
      });
    } else if (item?.isDictionary || item?.isCollection) {
      // No options preloaded: lazily query when user focuses this attribute.
      row.appendChild(optionWrap);
      input.addEventListener('click', onInputClickToggle);
    }

    if (hasOptions || item?.isDictionary || item?.isCollection) {
      row.addEventListener('mouseenter', () => {
        pointerInsideRow = true;
        clearOptionHideTimer();
      });
      row.addEventListener('mouseleave', () => {
        pointerInsideRow = false;
        // Keep options open while interacting inside current attribute row.
        // Close is handled by outside click to avoid accidental hide on tiny gaps.
      });
      row.addEventListener('focusin', () => {
        clearOptionHideTimer();
      });
    }

    container.appendChild(row);
  });
}

function collectAttributesFromFieldEditor() {
  const container = editorEl('draftAttrFields');
  if (!container || !draftAttributeCatalog.length) return [];
  const rows = Array.from(container.querySelectorAll('.attr-field-row'));
  const result = [];
  rows.forEach((row) => {
    const input = row.querySelector('.attr-editor-input');
    if (!input) return;
    const id = Number(input.dataset.attrId || 0);
    if (!id) return;
    if (HIDDEN_ATTR_IDS.has(id)) return;
    const mode = input.dataset.mode || 'text';

    const checkedOptions = Array.from(row.querySelectorAll('.attr-option-check:checked')).map((cb) => ({
      value: String(cb.dataset.value || '').trim(),
      dictionaryValueId: Number(cb.dataset.dictionaryValueId || 0)
    })).filter((x) => x.value);

    if (mode === 'dictionary' && checkedOptions.length) {
      const item = draftAttributeCatalog.find((x) => Number(x?.id || 0) === id);
      const allowMulti = !!item?.isCollection;
      const values = (allowMulti ? checkedOptions : checkedOptions.slice(0, 1)).map((x) => ({
        value: x.value,
        dictionary_value_id: x.dictionaryValueId > 0 ? x.dictionaryValueId : undefined
      }));
      result.push({ id, values });
      return;
    }

    const raw = String(input.value || '').trim();
    if (!raw) return;
    const item = draftAttributeCatalog.find((x) => Number(x?.id || 0) === id);
    const values = item?.isCollection
      ? raw.split(/[#\n]/).map((x) => x.trim()).filter(Boolean)
      : [raw];
    if (!values.length) return;
    result.push({
      id,
      values: values.map((v) => ({ value: v }))
    });
  });
  return applyBlockedAndEmptyFilter(result, true);
}

function syncAttributesTextareaFromFields() {
  const fieldAttrs = collectAttributesFromFieldEditor();
  let base = Array.isArray(draftAutoAttributes) ? JSON.parse(JSON.stringify(draftAutoAttributes)) : [];
  const text = editorEl('draftFieldAttributes')?.value?.trim() || '';
  if (text) {
    try {
      const parsed = JSON.parse(text);
      if (Array.isArray(parsed)) {
        base = mergeAttributesById(base, parsed);
      }
    } catch {
      // ignore invalid text JSON while typing in field editors
    }
  }
  const merged = applyGlobalDefaultVisibilityRules(
    applyBlockedAndEmptyFilter(mergeAttributesById(base, fieldAttrs), false)
  );
  draftAutoAttributes = merged;
  editorEl('draftFieldAttributes').value = JSON.stringify(merged, null, 2);
}

function getNextOfferId() {
  const start = 10001;
  const numbers = state.drafts
    .map((item) => {
      const payload = parsePayload(item);
      const ozon = payload?.ozon_item || {};
      const raw = ozon.offer_id || payload.offer_id;
      const num = Number(String(raw || '').trim());
      return Number.isFinite(num) ? num : null;
    })
    .filter((num) => num !== null);
  if (!numbers.length) return String(start);
  const max = Math.max(...numbers);
  return String(Math.max(start - 1, max) + 1);
}

function normalizeOfferId(raw) {
  const value = String(raw || '').trim();
  if (!value) return '';
  const num = Number(value);
  if (!Number.isFinite(num)) return '';
  if (num < 10000) return '';
  return String(Math.trunc(num));
}

function getAttributeById(attrs, id) {
  return (Array.isArray(attrs) ? attrs : []).find((x) => normalizeAttributeId(x) === id) || null;
}

function removeAttributeById(attrs, id) {
  return (Array.isArray(attrs) ? attrs : []).filter((x) => normalizeAttributeId(x) !== id);
}

function upsertAttributeStringValue(attrs, id, value) {
  const text = String(value || '').trim();
  const list = removeAttributeById(attrs, id);
  if (!text) return list;
  list.push({
    id,
    values: [{ value: text }]
  });
  return list;
}

function buildHashtagAttrValue(tagsRuText) {
  const tokens = parseTagsInput(tagsRuText)
    .map((x) => String(x || '').trim())
    .filter(Boolean)
    .map((x) => x.replace(/\s+/g, '_').replace(/_+/g, '_').replace(/^_+|_+$/g, ''))
    .filter(Boolean)
    .map((x) => (x.startsWith('#') ? x : `#${x}`));
  return tokens.join(' ');
}

function buildDefaultRichContent(imageUrl = '') {
  return {
    content: [
      {
        widgetName: 'raShowcase',
        type: 'roll',
        blocks: [
          {
            imgLink: '',
            img: {
              src: imageUrl,
              srcMobile: imageUrl,
              alt: '',
              position: 'width_full',
              positionMobile: 'width_full',
              widthMobile: 294,
              heightMobile: 302
            }
          }
        ]
      }
    ],
    version: 0.3
  };
}

function parseRichContentJson(text) {
  const raw = String(text || '').trim();
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : null;
  } catch {
    return null;
  }
}

function extractRichContentImageUrls(obj) {
  const blocks = Array.isArray(obj?.content?.[0]?.blocks) ? obj.content[0].blocks : [];
  return blocks
    .map((b) => unproxyImageUrl(String(b?.img?.src || b?.img?.srcMobile || '').trim()))
    .filter(Boolean);
}

function applyRichContentImages(obj, imageUrls) {
  const base = obj && typeof obj === 'object' ? JSON.parse(JSON.stringify(obj)) : buildDefaultRichContent('');
  if (!Array.isArray(base.content)) base.content = [];
  if (!base.content[0] || typeof base.content[0] !== 'object') {
    base.content[0] = { widgetName: 'raShowcase', type: 'roll', blocks: [] };
  }
  if (!Array.isArray(base.content[0].blocks)) base.content[0].blocks = [];
  base.content[0].widgetName = base.content[0].widgetName || 'raShowcase';
  base.content[0].type = base.content[0].type || 'roll';
  base.content[0].blocks = (Array.isArray(imageUrls) ? imageUrls : [])
    .map((url) => unproxyImageUrl(String(url || '').trim()))
    .filter(Boolean)
    .map((url) => ({
      imgLink: '',
      img: {
        src: url,
        srcMobile: url,
        alt: '',
        position: 'width_full',
        positionMobile: 'width_full',
        widthMobile: 294,
        heightMobile: 302
      }
    }));
  if (typeof base.version !== 'number') base.version = 0.3;
  return base;
}

function syncRichJsonFromImageList() {
  const editor = editorEl('draftFieldRichContentJson');
  if (!editor) return;
  const current = parseRichContentJson(editor.value) || buildDefaultRichContent(draftImages[0] || '');
  const next = applyRichContentImages(current, draftRichImages);
  editor.value = JSON.stringify(next, null, 2);
}

function getDropImageUrl(dt) {
  if (!dt) return '';
  const byMime = unproxyImageUrl(String(dt.getData('application/x-draft-image-url') || '').trim());
  if (byMime) return byMime;
  const byUri = unproxyImageUrl(String(dt.getData('text/uri-list') || '').trim());
  if (/^https?:\/\//i.test(byUri)) return byUri;
  const txt = unproxyImageUrl(String(dt.getData('text/plain') || '').trim());
  if (/^https?:\/\//i.test(txt)) return txt;
  return '';
}

function renderDraftRichImages() {
  const list = editorEl('draftRichImageList');
  if (!list) return;
  list.innerHTML = '';

  draftRichImages.forEach((url, index) => {
    const card = document.createElement('div');
    card.className = 'image-item-card';
    card.draggable = true;
    card.dataset.index = String(index);

    const img = document.createElement('img');
    img.src = proxyImageUrl(url);
    img.alt = 'rich-image';
    img.referrerPolicy = 'no-referrer';

    const actions = document.createElement('div');
    actions.className = 'image-item-actions';
    const label = document.createElement('span');
    label.textContent = `#${index + 1}`;
    const del = document.createElement('button');
    del.className = 'image-delete';
    del.textContent = '删除';
    del.addEventListener('click', () => {
      draftRichImages.splice(index, 1);
      renderDraftRichImages();
      syncRichJsonFromImageList();
    });
    actions.append(label, del);

    card.append(img, actions);
    list.appendChild(card);

    card.addEventListener('dragstart', (e) => {
      e.dataTransfer?.setData('application/x-rich-image-index', String(index));
    });
    card.addEventListener('dragover', (e) => e.preventDefault());
    card.addEventListener('drop', (e) => {
      e.preventDefault();
      const fromRich = Number(e.dataTransfer?.getData('application/x-rich-image-index'));
      const toIndex = Number(card.dataset.index);
      if (Number.isFinite(fromRich) && fromRich >= 0 && fromRich !== toIndex) {
        const moved = draftRichImages.splice(fromRich, 1)[0];
        draftRichImages.splice(toIndex, 0, moved);
        renderDraftRichImages();
        syncRichJsonFromImageList();
        return;
      }
      const dropUrl = getDropImageUrl(e.dataTransfer);
      if (dropUrl) {
        draftRichImages.splice(toIndex + 1, 0, dropUrl);
        renderDraftRichImages();
        syncRichJsonFromImageList();
      }
    });
  });

  list.ondragover = (e) => e.preventDefault();
  list.ondrop = (e) => {
    e.preventDefault();
    const dropUrl = getDropImageUrl(e.dataTransfer);
    if (!dropUrl) return;
    draftRichImages.push(dropUrl);
    renderDraftRichImages();
    syncRichJsonFromImageList();
  };
}

function initDraftRichContentEditor(attrs, imageUrls) {
  const richAttr = getAttributeById(attrs, 11254);
  const richText = String(richAttr?.values?.[0]?.value || '').trim();
  let parsed = parseRichContentJson(richText);
  if (!parsed) {
    parsed = buildDefaultRichContent((Array.isArray(imageUrls) ? imageUrls[0] : '') || '');
  }
  draftRichImages = extractRichContentImageUrls(parsed);
  if (!draftRichImages.length && Array.isArray(imageUrls) && imageUrls[0]) {
    draftRichImages = [imageUrls[0]];
    parsed = applyRichContentImages(parsed, draftRichImages);
  }
  editorEl('draftFieldRichContentJson').value = JSON.stringify(parsed, null, 2);
  renderDraftRichImages();
}

function syncRichImagesFromEditorText() {
  const raw = editorEl('draftFieldRichContentJson')?.value?.trim() || '';
  const parsed = parseRichContentJson(raw);
  if (!parsed) return;
  draftRichImages = extractRichContentImageUrls(parsed);
  renderDraftRichImages();
}

function setDraftImages(list) {
  draftImages = normalizeImageUrls(list);
  renderDraftImages();
}

function renderDraftImages() {
  const list = editorEl('draftImageList');
  if (!list) return;
  list.innerHTML = '';
  draftImages.forEach((url, index) => {
    const card = document.createElement('div');
    card.className = 'image-item-card';
    card.draggable = true;
    card.dataset.index = String(index);

    const img = document.createElement('img');
    img.src = proxyImageUrl(url);
    img.alt = 'image';
    img.referrerPolicy = 'no-referrer';

    const actions = document.createElement('div');
    actions.className = 'image-item-actions';
    const label = document.createElement('span');
    label.textContent = `#${index + 1}`;
    const del = document.createElement('button');
    del.className = 'image-delete';
    del.textContent = '删除';
    del.addEventListener('click', () => {
      draftImages.splice(index, 1);
      renderDraftImages();
    });
    actions.append(label, del);

    card.append(img, actions);
    list.appendChild(card);

    card.addEventListener('dragstart', (e) => {
      card.classList.add('dragging');
      e.dataTransfer?.setData('text/plain', String(index));
      e.dataTransfer?.setData('application/x-draft-image-url', String(url));
      e.dataTransfer?.setData('text/uri-list', String(url));
    });
    card.addEventListener('dragend', () => {
      card.classList.remove('dragging');
    });
    card.addEventListener('dragover', (e) => {
      e.preventDefault();
    });
    card.addEventListener('drop', (e) => {
      e.preventDefault();
      const fromIndex = Number(e.dataTransfer?.getData('text/plain'));
      const toIndex = Number(card.dataset.index);
      if (Number.isNaN(fromIndex) || Number.isNaN(toIndex) || fromIndex === toIndex) return;
      const moved = draftImages.splice(fromIndex, 1)[0];
      draftImages.splice(toIndex, 0, moved);
      renderDraftImages();
    });
  });
}

function buildEditorPayload(originalPayload) {
  ensureEditorCategoryTypeConsistency({ updateUi: true, silent: true });
  draftImages = normalizeImageUrls(draftImages);
  draftRichImages = normalizeImageUrls(draftRichImages);
  const tags = parseTagsInput(editorEl('draftFieldTags').value);
  const tagsRu = parseTagsInput(editorEl('draftFieldTagsRu').value);
  const richContentTextRaw = editorEl('draftFieldRichContentJson')?.value?.trim() || '';
  const richParsed = parseRichContentJson(richContentTextRaw);
  if (!richParsed) {
    throw new Error('富内容 JSON 格式错误');
  }
  const richContentText = JSON.stringify(applyRichContentImages(richParsed, draftRichImages));
  editorEl('draftFieldRichContentJson').value = JSON.stringify(JSON.parse(richContentText), null, 2);

  let attributes = [];
  try {
    const fieldAttrs = collectAttributesFromFieldEditor();
    const attrText = editorEl('draftFieldAttributes')?.value?.trim() || '';
    let textAttrs = [];
    if (attrText) {
      const parsed = JSON.parse(attrText);
      textAttrs = Array.isArray(parsed) ? parsed : [];
    }
    const autoAttrs = Array.isArray(draftAutoAttributes)
      ? JSON.parse(JSON.stringify(draftAutoAttributes))
      : [];
    attributes = mergeAttributesById(autoAttrs, textAttrs);
    attributes = mergeAttributesById(attributes, fieldAttrs);
    attributes = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(attributes, true));
    attributes = removeAttributeById(attributes, 23171);
    attributes = removeAttributeById(attributes, 11254);
    const hashtagLine = buildHashtagAttrValue(editorEl('draftFieldTagsRu').value || '');
    attributes = upsertAttributeStringValue(attributes, 23171, hashtagLine);
    attributes = upsertAttributeStringValue(attributes, 11254, richContentText);
  } catch {
    throw new Error('类目属性输入格式错误');
  }

  const parseNumber = (v) => {
    const num = Number(String(v || '').trim());
    return Number.isFinite(num) ? num : null;
  };

  const parseNumberOrDefault = (v, fallback) => {
    const num = parseNumber(v);
    return num ?? fallback;
  };

  const categoryId = parseNumber(editorEl('draftFieldCategoryId').value);
  const typeId = parseNumber(editorEl('draftFieldTypeId').value);
  const offerIdValue = normalizeOfferId(editorEl('draftFieldOfferId').value) || getNextOfferId();
  editorEl('draftFieldOfferId').value = offerIdValue;

  const ozonItem = {
    offer_id: offerIdValue,
    model_name: editorEl('draftFieldModelName').value.trim() || undefined,
    name: editorEl('draftFieldNameRu').value.trim() || editorEl('draftFieldName').value.trim(),
    description: editorEl('draftFieldDescriptionRu').value.trim() || editorEl('draftFieldDescription').value.trim(),
    price: editorEl('draftFieldPrice').value ? String(editorEl('draftFieldPrice').value).trim() : undefined,
    currency_code: editorEl('draftFieldCurrency').value.trim() || 'CNY',
    vat: editorEl('draftFieldVat').value.trim() || '0',
    barcode: editorEl('draftFieldBarcode').value.trim() || undefined,
    description_category_id: categoryId ?? undefined,
    type_id: typeId ?? undefined,
    depth: parseNumberOrDefault(editorEl('draftFieldDepth').value, 20),
    width: parseNumberOrDefault(editorEl('draftFieldWidth').value, 20),
    height: parseNumberOrDefault(editorEl('draftFieldHeight').value, 20),
    weight: parseNumber(editorEl('draftFieldWeight').value),
    images: draftImages,
    attributes
  };

  const payload = { ...originalPayload };
  const collectedRead = readCollectedEditor(originalPayload);
  const zhName = editorEl('draftFieldName').value.trim();
  const zhDescription = editorEl('draftFieldDescription').value.trim();
  payload.title_zh = zhName || payload.title_zh || payload.title_raw || payload.title || '';
  payload.description_zh = zhDescription || payload.description_zh || payload.description_raw || payload.description || '';
  payload.tags_zh = tags;
  payload.tags = tags;
  payload.title_ru = editorEl('draftFieldNameRu').value.trim();
  payload.description_ru = editorEl('draftFieldDescriptionRu').value.trim();
  payload.tags_ru = tagsRu;
  payload.title = payload.title_zh || payload.title || '';
  payload.description = payload.description_zh || payload.description || '';
  payload.model_name = ozonItem.model_name || payload.model_name || '';
  if (categoryId != null) payload.description_category_id = categoryId;
  else delete payload.description_category_id;
  if (typeId != null) payload.type_id = typeId;
  else delete payload.type_id;
  payload.images = draftImages;
  payload.images_selected = draftImages.map((url) => ({ url }));
  payload.primary_image = draftImages[0] || payload.primary_image || '';
  payload.collected_1688 = collectedRead.collected;
  payload.raw_1688 = collectedRead.collected;
  payload.ozon_item = ozonItem;
  payload.category_candidates = Array.isArray(draftCategoryCandidates) ? draftCategoryCandidates : [];
  payload.category_recommendation = draftCategoryRecommendMeta && typeof draftCategoryRecommendMeta === 'object'
    ? { ...draftCategoryRecommendMeta }
    : null;
  payload.ai_snapshot = buildEditorSnapshot(ozonItem, attributes, collectedRead.collected);

  return payload;
}

function fillDraftEditor(draft) {
  draftEditorHydrating = true;
  state.selectedDraft = draft;
  const payload = parsePayload(draft);
  const snapshot = payload.ai_snapshot && typeof payload.ai_snapshot === 'object' ? payload.ai_snapshot : {};
  const ozon = payload.ozon_item || {};
  const titleZh = payload.title_zh || snapshot.title_zh || payload.title_raw || payload.title || '';
  const descriptionZh = payload.description_zh || snapshot.description_zh || payload.description_raw || payload.description || '';
  const fallbackRuName = hasCyrillic(ozon.name || '') ? String(ozon.name || '') : '';
  const fallbackRuDesc = hasCyrillic(ozon.description || '') ? String(ozon.description || '') : '';
  const images = ozon.images || snapshot.images || payload.images || getPayloadImages(payload);
  const baseAttrs = Array.isArray(ozon.attributes)
    ? ozon.attributes
    : (Array.isArray(snapshot.attributes) ? snapshot.attributes : (Array.isArray(payload.attributes) ? payload.attributes : []));
  draftAutoAttributes = Array.isArray(baseAttrs)
    ? applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(JSON.parse(JSON.stringify(baseAttrs)), false))
    : [];
  draftCategoryCandidates = normalizeDraftCategoryCandidates(
    payload.category_candidates
    || snapshot.category_candidates
    || []
  );
  draftCategoryRecommendMeta = payload.category_recommendation && typeof payload.category_recommendation === 'object'
    ? { ...payload.category_recommendation }
    : (snapshot.category_recommendation && typeof snapshot.category_recommendation === 'object'
      ? { ...snapshot.category_recommendation }
      : null);

  editorEl('draftTitle').textContent = (payload.title_raw || titleZh) ? `草稿编辑：${payload.title_raw || titleZh}` : '草稿编辑';
  editorEl('draftMeta').textContent = `ID: ${draft.id} | 状态: ${draft.status || 'draft'}`;

  editorEl('draftFieldName').value = titleZh;
  editorEl('draftFieldModelName').value = ozon.model_name || payload.model_name || snapshot.model_name || '';
  editorEl('draftFieldNameRu').value = payload.title_ru || payload.name_ru || snapshot.title_ru || fallbackRuName || '';
  const fallbackOfferId = normalizeOfferId(ozon.offer_id || snapshot.offer_id || payload.offer_id) || getNextOfferId();
  editorEl('draftFieldOfferId').value = fallbackOfferId;
  editorEl('draftFieldPrice').value = ozon.price || snapshot.price || payload.price || payload.price_raw || '';
  editorEl('draftFieldCurrency').value = ozon.currency_code || snapshot.currency_code || payload.currency_code || 'CNY';
  editorEl('draftFieldVat').value = ozon.vat || payload.vat || '0';
  editorEl('draftFieldDescription').value = descriptionZh;
  editorEl('draftFieldDescriptionRu').value = payload.description_ru || snapshot.description_ru || fallbackRuDesc || '';
  editorEl('draftFieldTags').value = (payload.tags_zh || snapshot.tags_zh || payload.tags || []).join('#');
  editorEl('draftFieldTagsRu').value = (payload.tags_ru || snapshot.tags_ru || []).join('#');

  editorEl('draftFieldCategoryId').value = ozon.description_category_id || snapshot.description_category_id || payload.description_category_id || '';
  const selectedCategoryId = editorEl('draftFieldCategoryId').value;
  const selectedTypeId = ozon.type_id || snapshot.type_id || payload.type_id || '';
  state.categoryExpanded = {};
  state.categoryPanelOpen = false;
  if (state.categoryTree) {
    renderCategorySelects(state.categoryTree, selectedCategoryId, selectedTypeId);
  } else {
    renderCategorySelects([], selectedCategoryId, selectedTypeId);
    setEditorStatus('加载类目树...');
    loadDraftCategoryTree()
      .then((tree) => {
        renderCategorySelects(tree, selectedCategoryId, selectedTypeId);
        setEditorStatus('类目树已加载');
      })
      .catch(() => {});
  }
  editorEl('draftFieldTypeId').value = selectedTypeId;
  editorEl('draftFieldBarcode').value = ozon.barcode || payload.barcode || '';
  editorEl('draftFieldDepth').value = ozon.depth || snapshot.depth || 20;
  editorEl('draftFieldWidth').value = ozon.width || snapshot.width || 20;
  editorEl('draftFieldHeight').value = ozon.height || snapshot.height || 20;
  editorEl('draftFieldWeight').value = ozon.weight || snapshot.weight || 100;
  fillCollectedEditor(payload);

  setDraftImages(images);
  initDraftRichContentEditor(draftAutoAttributes, images);
  editorEl('draftFieldAttributes').value = JSON.stringify(draftAutoAttributes || [], null, 2);
  renderDraftAttributeFields(draftAttributeCatalog, draftAutoAttributes);
  renderDraftCategoryCandidates();
  loadDraftAttributeCatalog({ silent: true, valuesLimit: 40 }).catch(() => {});
  updateRuZhPreview();

  const link = editorEl('draftSourceLink');
  const url = getDraftSourceUrl(payload);
  if (url) {
    link.href = url;
    link.style.display = 'inline-flex';
  } else {
    link.href = '#';
    link.style.display = 'none';
  }

  renderDraftPublishInfo(draft);
  setEditorStatus('已载入草稿');
  setActiveView('draft-edit');
  draftEditorHydrating = false;
}

function stripJsonFence(text) {
  const value = String(text || '').trim();
  if (!value.startsWith('```')) return value;
  const firstLineEnd = value.indexOf('\n');
  const lastFence = value.lastIndexOf('```');
  if (firstLineEnd >= 0 && lastFence > firstLineEnd) {
    return value.slice(firstLineEnd + 1, lastFence).trim();
  }
  return value.replace(/```/g, '').trim();
}

function unwrapPossiblyEncodedModelText(text) {
  let value = String(text || '').trim();
  if (!value) return '';

  // Some providers return a JSON string literal containing the real payload text.
  if ((value.startsWith('"') && value.endsWith('"')) || (value.startsWith("'") && value.endsWith("'"))) {
    try {
      const decoded = JSON.parse(value);
      if (typeof decoded === 'string' && decoded.trim()) {
        value = decoded.trim();
      }
    } catch {
      // keep original
    }
  }

  // Some providers return a JSON object string; try to extract assistant content.
  try {
    const parsed = JSON.parse(value);
    if (typeof parsed === 'string' && parsed.trim()) {
      return parsed.trim();
    }
    if (parsed && typeof parsed === 'object') {
      const content = parsed?.choices?.[0]?.message?.content;
      if (typeof content === 'string' && content.trim()) return content.trim();
      const outputText = parsed?.output_text;
      if (typeof outputText === 'string' && outputText.trim()) return outputText.trim();
    }
  } catch {
    // keep raw text
  }

  return value;
}

function tryParseJsonFromText(text) {
  const cleaned = stripJsonFence(unwrapPossiblyEncodedModelText(text));
  try {
    return JSON.parse(cleaned);
  } catch {
    const start = cleaned.indexOf('{');
    const end = cleaned.lastIndexOf('}');
    if (start >= 0 && end > start) {
      try {
        return JSON.parse(cleaned.slice(start, end + 1));
      } catch {
        return null;
      }
    }
  }
  return null;
}

function parseLooseAIOutput(text) {
  const content = unwrapPossiblyEncodedModelText(text);
  const getBlock = (label) => {
    const pattern = new RegExp(`${label}\\s*[:：]\\s*([\\s\\S]*?)(?=\\n\\s*[A-Za-z\\u4e00-\\u9fa5_]+\\s*[:：]|$)`, 'i');
    const match = content.match(pattern);
    return match ? match[1].trim() : '';
  };
  const nameZh = getBlock('中文标题|标题\\s*\\(中文\\)|name_zh');
  const nameRu = getBlock('俄文标题|标题\\s*\\(俄文\\)|name_ru');
  const descZh = getBlock('中文描述|描述\\s*\\(中文\\)|description_zh');
  const descRu = getBlock('俄文描述|描述\\s*\\(俄文\\)|description_ru');
  const tagsZh = getBlock('中文标签|标签\\s*\\(中文\\)|tags_zh');
  const tagsRu = getBlock('俄文标签|标签\\s*\\(俄文\\)|tags_ru');
  const splitTags = (value) =>
    String(value || '')
      .split(/[#，,、|/;；\n\t ]+/)
      .map((x) => x.trim())
      .filter(Boolean);
  return {
    name_zh: nameZh,
    name_ru: nameRu,
    description_zh: descZh,
    description_ru: descRu,
    tags_zh: splitTags(tagsZh),
    tags_ru: splitTags(tagsRu)
  };
}

function parseJsonLikeFields(text) {
  const content = unwrapPossiblyEncodedModelText(text);
  const readStringField = (keys) => {
    for (const key of keys) {
      const strict = new RegExp(`["']?${key}["']?\\s*:\\s*["']([\\\\s\\\\S]*?)["'](?=\\s*,|\\s*}|\\s*$)`, 'i');
      const strictMatch = content.match(strict);
      if (strictMatch && strictMatch[1]) {
        return strictMatch[1]
          .replace(/\\"/g, '"')
          .replace(/\\n/g, '\n')
          .trim();
      }

      // tolerate truncated JSON string values: no closing quote before end
      const loose = new RegExp(`["']?${key}["']?\\s*:\\s*["']([\\\\s\\\\S]*?)(?=(?:\\s*,\\s*["'][A-Za-z0-9_]+["']\\s*:)|\\s*}|\\s*$)`, 'i');
      const looseMatch = content.match(loose);
      if (looseMatch && looseMatch[1]) {
        const value = looseMatch[1].replace(/["']\\s*$/, '');
        if (!value.trim()) continue;
        return value
          .replace(/\\"/g, '"')
          .replace(/\\n/g, '\n')
          .trim();
      }

      // tolerate value running to end of response
      const tail = new RegExp(`["']?${key}["']?\\s*:\\s*["']([\\\\s\\\\S]*)$`, 'i');
      const tailMatch = content.match(tail);
      if (tailMatch && tailMatch[1]) {
        const value = tailMatch[1].replace(/["'}\\s]*$/, '');
        if (!value.trim()) continue;
        return value
          .replace(/\\"/g, '"')
          .replace(/\\n/g, '\n')
          .trim();
      }

    }
    return '';
  };
  const readArrayField = (keys) => {
    for (const key of keys) {
      const regex = new RegExp(`["']?${key}["']?\\s*:\\s*\\[([\\\\s\\\\S]*?)\\](?=\\s*,|\\s*}|\\s*$)`, 'i');
      const match = content.match(regex);
      if (!match) continue;
      const body = match[1] || '';
      const items = Array.from(body.matchAll(/["']([^"']+)["']/g)).map((m) => String(m[1] || '').trim()).filter(Boolean);
      if (items.length) return items;
    }
    return [];
  };
  return {
    name_zh: readStringField(['name_zh', 'title_zh', 'nameZh', 'titleZh']),
    description_zh: readStringField(['description_zh', 'desc_zh', 'descriptionZh']),
    tags_zh: readArrayField(['tags_zh', 'tagsZh', 'keywords_zh']),
    name_ru: readStringField(['name_ru', 'title_ru', 'nameRu', 'titleRu']),
    description_ru: readStringField(['description_ru', 'desc_ru', 'descriptionRu']),
    tags_ru: readArrayField(['tags_ru', 'tagsRu', 'keywords_ru'])
  };
}

function pickFirstValue(obj, keys) {
  for (const key of keys) {
    const value = obj?.[key];
    if (typeof value === 'string' && value.trim()) return value.trim();
    if (Array.isArray(value) && value.length) return value;
  }
  return null;
}

function normalizeTags(value) {
  if (Array.isArray(value)) {
    return value.map((x) => String(x || '').trim()).filter(Boolean);
  }
  return String(value || '')
    .split(/[#，,、|/;；\n\t ]+/)
    .map((x) => x.trim())
    .filter(Boolean);
}

function normalizeAIResult(raw) {
  const obj = raw && typeof raw === 'object' ? raw : null;
  if (!obj) return null;

  const zh = obj.zh && typeof obj.zh === 'object' ? obj.zh : {};
  const ru = obj.ru && typeof obj.ru === 'object' ? obj.ru : {};

  const result = {
    name_zh: pickFirstValue(obj, ['name_zh', 'title_zh', 'nameZh', 'titleZh']) || pickFirstValue(zh, ['name', 'title']) || '',
    description_zh: pickFirstValue(obj, ['description_zh', 'desc_zh', 'descriptionZh']) || pickFirstValue(zh, ['description', 'desc']) || '',
    tags_zh: normalizeTags(
      pickFirstValue(obj, ['tags_zh', 'keywords_zh', 'tagsZh']) || pickFirstValue(zh, ['tags', 'keywords']) || []
    ),
    name_ru: pickFirstValue(obj, ['name_ru', 'title_ru', 'nameRu', 'titleRu']) || pickFirstValue(ru, ['name', 'title']) || '',
    description_ru: pickFirstValue(obj, ['description_ru', 'desc_ru', 'descriptionRu']) || pickFirstValue(ru, ['description', 'desc']) || '',
    tags_ru: normalizeTags(
      pickFirstValue(obj, ['tags_ru', 'keywords_ru', 'tagsRu']) || pickFirstValue(ru, ['tags', 'keywords']) || []
    )
  };

  const hasAny = !!(
    result.name_zh ||
    result.description_zh ||
    result.tags_zh.length ||
    result.name_ru ||
    result.description_ru ||
    result.tags_ru.length
  );
  return hasAny ? result : null;
}

async function repairAIOutputToJson(rawOutput, apiBase, apiKey, model) {
  if (!rawOutput || !model) return null;
  const prompt =
    '将下面内容转换为严格 JSON，只输出 JSON 对象，不要解释。字段固定：' +
    '{"name_zh":"","description_zh":"","tags_zh":[""],"name_ru":"","description_ru":"","tags_ru":[""]}\\n' +
    `原始内容：${String(rawOutput).slice(0, 12000)}`;
  try {
    const data = await apiRequest('/api/model/chat', {
      method: 'POST',
      body: { apiBase, apiKey, model, prompt }
    });
    const text = unwrapPossiblyEncodedModelText(data?.output || '');
    const parsed = tryParseJsonFromText(text);
    if (parsed) return normalizeAIResult(parsed) || normalizeAIResult(tryParseJsonFromText(JSON.stringify(parsed)));
    const loose = parseLooseAIOutput(text);
    return normalizeAIResult(loose);
  } catch {
    return null;
  }
}

async function fillMissingRuFields(result, apiBase, apiKey, model) {
  const safe = { ...(result || {}) };
  const isLikelyTruncatedRuDescription = (() => {
    const text = String(safe.description_ru || '').trim();
    if (!text) return true;
    if (text.length < 40) return true;
    // Heuristic: truncated streaming fragments often end with an unfinished word and no punctuation.
    const hasEndingPunctuation = /[.!?。！？…]$/.test(text);
    return !hasEndingPunctuation;
  })();
  const needRu =
    !safe.name_ru ||
    !safe.description_ru ||
    isLikelyTruncatedRuDescription ||
    !Array.isArray(safe.tags_ru) ||
    safe.tags_ru.length === 0;
  if (!needRu || !model) return safe;
  const prompt =
    '你是俄罗斯本地电商文案编辑（Ozon/Wildberries 风格）。把中文商品信息改写为“俄罗斯买家常见、自然、不生硬”的俄文，只返回 JSON。\\n' +
    '要求：\\n' +
    '1) title_ru 像俄语电商标题：先商品名，再核心规格/材质/场景，避免直译腔。\\n' +
    '2) description_ru 使用自然俄语电商营销文案风格，2-4 句，强调设计、材质、佩戴/使用感受、搭配场景、送礼场景，但语气要克制。\\n' +
    '3) 可以写成类似俄语商品卡常见表达：\"Женские ... с ...\"、\"Подойдут для повседневных образов и особых случаев\"、\"Отличный вариант подарка\"，但前提是必须与商品真实信息匹配。\\n' +
    '4) 风格词使用非常严格：不要擅自加入 boho、винтаж、этнический、казахский стиль、башкирский орнамент 等风格词。只有当输入信息里明确出现对应风格、民族元素、纹样、文化来源时，才可使用。\\n' +
    '5) 如果没有明确风格证据，改用中性表达：\"лаконичный дизайн\"、\"выразительный дизайн\"、\"декоративные детали\"、\"аккуратно смотрятся в образе\"。\\n' +
    '6) 对本店常见风格，最多只在输入信息明确支持时少量使用：\"казахский стиль\"、\"башкирский орнамент\"。不要默认加入。\\n' +
    '7) 不夸大，不编造未提供的参数、材质、功效、品牌、认证、疗效，不写\"лучший\"\"идеальный\"\"премиум\"等过度承诺。\\n' +
    '8) 如果信息不足，使用安全、泛化但自然的表达，例如设计、适用场景、搭配性；不要捏造细节。\\n' +
    '9) tags_ru 为 5-10 个俄语关键词数组，不带 #。\\n' +
    '10) 只输出 JSON：{"name_ru":"","description_ru":"","tags_ru":[""]}。\\n' +
    `输入：${JSON.stringify({ name_zh: safe.name_zh || '', description_zh: safe.description_zh || '', tags_zh: safe.tags_zh || [] })}`;
  try {
    const data = await apiRequest('/api/model/chat', {
      method: 'POST',
      body: { apiBase, apiKey, model, prompt }
    });
    const text = unwrapPossiblyEncodedModelText(data?.output || '');
    const parsed = tryParseJsonFromText(text) || parseJsonLikeFields(text) || parseLooseAIOutput(text);
    const normalized = normalizeAIResult(parsed);
    if (normalized?.name_ru) safe.name_ru = normalized.name_ru;
    if (normalized?.description_ru) safe.description_ru = normalized.description_ru;
    if (Array.isArray(normalized?.tags_ru) && normalized.tags_ru.length) safe.tags_ru = normalized.tags_ru;
  } catch {
    // keep existing values
  }
  return safe;
}

async function generateDraftByAI() {
  if (!state.selectedDraft) {
    alert('请先选择草稿');
    return;
  }
  const apiBase = el('modelApiBase')?.value?.trim() || '';
  const apiKey = el('modelApiKey')?.value?.trim() || '';
  const model = el('modelName')?.value?.trim() || '';

  const payload = parsePayload(state.selectedDraft);
  const collectedRead = readCollectedEditor(payload);
  const collected = collectedRead.collected;
  const input = {
    source: payload.source_site || payload.source || '1688',
    title: collected.title || payload.title_zh || payload.title || payload.title_raw || payload.name || '',
    description:
      collected.detail_text ||
      (Array.isArray(collected.detail_points) ? collected.detail_points.join('\n') : '') ||
      payload.description_zh ||
      payload.description ||
      payload.description_raw ||
      '',
    price: collected.price_range || collected.price || payload.price || payload.price_raw || '',
    tags: payload.tags_zh || payload.tags || [],
    attributes: collected.attributes || payload.attributes || payload.props || [],
    sku_options: collected.sku_options || [],
    category_path: collected.category_breadcrumb || [],
    shop: {
      name: collected.shop_name || '',
      url: collected.shop_url || ''
    },
    min_order_qty: collected.min_order_qty || '',
    unit: collected.unit || '',
    freight_info: collected.freight_info || '',
    meta_description: collected.meta_description || '',
    images: (Array.isArray(collected.image_urls) && collected.image_urls.length) ? collected.image_urls : getPayloadImages(payload),
    collected_raw: collected
  };

  const prompt =
    '你是跨境电商商品文案助手。任务：根据给定采集信息，生成上架用中俄文案，其中俄文必须符合俄罗斯本地电商写法。\\n' +
    '硬性规则（必须严格遵守）：\\n' +
    '1) 只输出一个 JSON 对象，不能输出任何解释、前后缀、Markdown、代码块。\\n' +
    '2) 输出必须以 { 开始、以 } 结束。\\n' +
    '3) 字段名必须完全一致：name_zh, description_zh, tags_zh, name_ru, description_ru, tags_ru。\\n' +
    '4) tags_zh 和 tags_ru 必须是字符串数组；每个数组 3-8 个标签；不要带 #。\\n' +
    '5) 文案要简洁、可上架；禁止返回 null。\\n' +
    '6) 若信息不足，也要基于已知信息给出合理结果。\\n' +
    '7) 俄文写作要求（重点）：\\n' +
    '   - 使用俄语母语电商表达，避免中文直译语序和生硬词。\\n' +
    '   - name_ru 像俄罗斯平台商品标题：商品名 + 核心特征 + 场景（自然、可检索）。\\n' +
    '   - description_ru 用俄罗斯电商常见的自然营销语气，2-4 句，强调设计/材质/佩戴或使用场景/送礼场景/核心卖点。\\n' +
    '   - 允许适度营销表达，例如“лаконичный дизайн”, “легко сочетается с разными образами”, “подойдет для повседневной носки и особых случаев”, “отличный вариант подарка”。\\n' +
    '   - 这些表达只能建立在已知商品信息之上，不能货不对板，不能把普通商品写成高端、专业、医疗、功能型商品。\\n' +
    '   - 风格词必须慎用：不要擅自添加 boho、винтаж、этнический、минимализм、ретро、казахский стиль、башкирский орнамент 等词。只有采集信息、属性、标题、描述里明确出现对应风格/文化/纹样证据时才能写。\\n' +
    '   - 如果没有明确风格证据，优先写成中性俄语电商表达，如“с выразительным дизайном”, “с декоративными элементами”, “в лаконичном исполнении”。\\n' +
    '   - 对本店常见风格“казахский стиль”“башкирский орнамент”，也只能在输入信息明显支持时偶尔使用，不能默认套用到所有商品。\\n' +
    '   - 不要无意义堆词，不要过度营销词，不要编造参数、材质、品牌、功效、认证或适用人群。\\n' +
    '   - tags_ru 使用俄罗斯用户常搜关键词（俄文单词/短语），不要中文、拼音。\\n' +
    '8) 文案风格参考：\\n' +
    '   - 对饰品/服饰配件，可写成“Женские серьги/кольцо/браслет с ...”或“с декоративными элементами ...”。\\n' +
    '   - 第二句可写设计亮点、材质或佩戴搭配感受。\\n' +
    '   - 第三句可写适用场景，如日常穿搭、聚会、节日、送礼。\\n' +
    '   - 整体要像真实电商商品卡，不要像诗句、测评或夸张广告。\\n' +
    '输出模板（按此键名，不要改）：\\n' +
    '{"name_zh":"","description_zh":"","tags_zh":[""],"name_ru":"","description_ru":"","tags_ru":[""]}\\n' +
    `采集信息：${JSON.stringify(input)}`;

  setEditorStatus(collectedRead.jsonValid ? 'AI 生成中...' : '采集 JSON 格式无效，已按表单字段继续 AI 生成...');
  try {
    let categorySuggestion = null;
    try {
      categorySuggestion = await apiRequest('/api/ozon/catalog/resolver/recommend', {
        method: 'POST',
        body: {
          draftId: state.selectedDraft?.id || null,
          title: input.title,
          description: input.description,
          categoryPath: Array.isArray(input.category_path) ? input.category_path : [],
          tags: input.tags,
          attributes: input.attributes,
          collected: input.collected_raw,
          apiBase,
          apiKey,
          model,
          candidateLimit: 24
        }
      });
      if (categorySuggestion?.descriptionCategoryId) {
        editorEl('draftFieldCategoryId').value = String(categorySuggestion.descriptionCategoryId);
      }
      if (categorySuggestion?.typeId) {
        editorEl('draftFieldTypeId').value = String(categorySuggestion.typeId);
      }
      const categoryCandidates = Array.isArray(categorySuggestion?.candidates) ? categorySuggestion.candidates.slice() : [];
      if (categorySuggestion?.descriptionCategoryId && categorySuggestion?.typeId) {
        const exists = categoryCandidates.some((x) =>
          Number(x?.descriptionCategoryId || x?.categoryId || 0) === Number(categorySuggestion.descriptionCategoryId || 0)
          && Number(x?.typeId || 0) === Number(categorySuggestion.typeId || 0));
        if (!exists) {
          categoryCandidates.unshift({
            descriptionCategoryId: categorySuggestion.descriptionCategoryId,
            typeId: categorySuggestion.typeId,
            categoryPathRu: categorySuggestion.categoryPathRu || '',
            categoryPathZh: categorySuggestion.categoryPathZh || '',
            typeName: categorySuggestion.typeName || '',
            typeNameZh: categorySuggestion.typeNameZh || '',
            score: categorySuggestion.confidence || 0,
            source: categorySuggestion.source || ''
          });
        }
      }
      setDraftCategoryCandidates(categoryCandidates, {
        source: categorySuggestion?.source || '',
        confidence: categorySuggestion?.confidence || 0
      });
      if (categorySuggestion?.descriptionCategoryId && categorySuggestion?.typeId) {
        if (!state.categoryTree) {
          await loadDraftCategoryTree();
        }
        renderCategorySelects(
          state.categoryTree,
          editorEl('draftFieldCategoryId')?.value || null,
          editorEl('draftFieldTypeId')?.value || null
        );
      }
      if (Array.isArray(categorySuggestion?.items) && categorySuggestion.items.length) {
        draftAttributeCatalog = categorySuggestion.items;
        draftAutoAttributes = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(draftAutoAttributes, false));
        editorEl('draftFieldAttributes').value = JSON.stringify(draftAutoAttributes || [], null, 2);
        renderDraftAttributeFields(draftAttributeCatalog, draftAutoAttributes);
        renderDraftCategoryCandidates();
      } else {
        await loadDraftAttributeCatalog({ silent: true, includeValues: true });
      }
    } catch {
      // recommendation is best-effort; continue content generation
    }

    let finalPrompt = prompt;
    if (categorySuggestion?.descriptionCategoryId && categorySuggestion?.typeId) {
      finalPrompt +=
        '\\n类目推荐（优先采用）：' +
        JSON.stringify({
          description_category_id: categorySuggestion.descriptionCategoryId,
          type_id: categorySuggestion.typeId,
          path_ru: categorySuggestion.categoryPathRu || ''
        });
    }

    const data = await apiRequest('/api/model/chat', {
      method: 'POST',
      body: { apiBase, apiKey, model, prompt: finalPrompt }
    });
    const outputText = data?.output || '';
    const normalizedOutputText = unwrapPossiblyEncodedModelText(outputText);
    const parsed = tryParseJsonFromText(normalizedOutputText);
    let finalResult = null;
    if (parsed) {
      finalResult = normalizeAIResult(parsed);
      if (!finalResult && typeof parsed?.choices?.[0]?.message?.content === 'string') {
        const nested = tryParseJsonFromText(parsed.choices[0].message.content);
        finalResult = normalizeAIResult(nested) || normalizeAIResult(parseLooseAIOutput(parsed.choices[0].message.content));
      }
    }
    if (!finalResult) {
      finalResult = normalizeAIResult(parseLooseAIOutput(normalizedOutputText));
    }
    if (!finalResult) {
      finalResult = normalizeAIResult(parseJsonLikeFields(normalizedOutputText));
    }
    if (!finalResult) {
      finalResult = await repairAIOutputToJson(normalizedOutputText, apiBase, apiKey, model);
    }
    if (finalResult) {
      finalResult = await fillMissingRuFields(finalResult, apiBase, apiKey, model);
    }
    const hasAnyField = !!(finalResult && (finalResult.name_zh || finalResult.description_zh || finalResult.tags_zh?.length || finalResult.name_ru || finalResult.description_ru || finalResult.tags_ru?.length));
    if (!hasAnyField) {
      setEditorStatus(`模型返回格式异常，未提取到字段，已保留原内容（片段: ${String(normalizedOutputText).slice(0, 80)}）`);
      showReadonlyTextDialog('AI 原始返回全文', normalizedOutputText);
      return;
    }

    if (finalResult.name_zh) editorEl('draftFieldName').value = finalResult.name_zh;
    if (finalResult.description_zh) editorEl('draftFieldDescription').value = finalResult.description_zh;
    if (Array.isArray(finalResult.tags_zh)) editorEl('draftFieldTags').value = finalResult.tags_zh.join('#');

    if (finalResult.name_ru) editorEl('draftFieldNameRu').value = finalResult.name_ru;
    if (finalResult.description_ru) editorEl('draftFieldDescriptionRu').value = finalResult.description_ru;
    if (Array.isArray(finalResult.tags_ru)) editorEl('draftFieldTagsRu').value = finalResult.tags_ru.join('#');

    updateRuZhPreview();
    const categoryIdValue = Number(editorEl('draftFieldCategoryId')?.value || 0);
    let aiDoneStatus = 'AI 生成完成';
    if (categoryIdValue > 0) {
      const attrResult = await generateAttributesByAI({ silent: true, apiBase, apiKey, model });
      if (attrResult?.error) {
        aiDoneStatus = `AI 生成完成，必填补全失败: ${attrResult.error}`;
      } else {
        const missing = Array.isArray(attrResult?.missingRequired) ? attrResult.missingRequired : [];
        const requiredTotal = Number(attrResult?.requiredTotal || 0);
        const filled = Number(attrResult?.filled || 0);
        if (requiredTotal > 0) {
          if (missing.length) {
            aiDoneStatus = `AI 生成完成，必填已补全 ${filled}/${requiredTotal}，仍缺: ${missing.map((x) => x.id).join(', ')}`;
          } else {
            aiDoneStatus = `AI 生成完成，必填已补全 ${filled}/${requiredTotal}`;
          }
        }
      }
    }
    try {
      await saveDraftFromEditor({ silent: true, keepEditor: true });
      setEditorStatus(`${aiDoneStatus}，已自动保存`);
    } catch (saveErr) {
      setEditorStatus(`${aiDoneStatus}，自动保存失败: ${saveErr.message}`);
    }
  } catch (err) {
    setEditorStatus(`AI 生成失败: ${err.message}`);
    showReadonlyTextDialog('AI 生成失败原始信息', String(err?.stack || err?.message || err || ''));
  }
}

function parseAttributeAiRawArray(rawText) {
  const raw = unwrapPossiblyEncodedModelText(rawText || '');
  let parsed = tryParseJsonFromText(raw);
  if (!Array.isArray(parsed)) {
    if (parsed && typeof parsed === 'object') {
      if (Array.isArray(parsed.attributes)) parsed = parsed.attributes;
      else if (Array.isArray(parsed.values)) parsed = parsed.values;
      else if (Array.isArray(parsed.items)) parsed = parsed.items;
    }
  }
  if (!Array.isArray(parsed)) {
    const start = raw.indexOf('[');
    const end = raw.lastIndexOf(']');
    if (start >= 0 && end > start) {
      try {
        parsed = JSON.parse(raw.slice(start, end + 1));
      } catch {
        parsed = null;
      }
    }
  }
  return {
    raw,
    list: Array.isArray(parsed) ? parsed : []
  };
}

function buildAttrOptionLookup(catalogAttrs) {
  const lookup = new Map();
  (Array.isArray(catalogAttrs) ? catalogAttrs : []).forEach((item) => {
    const attrId = Number(item?.id || 0);
    if (!attrId) return;
    const values = Array.isArray(item?.values) ? item.values : [];
    if (!values.length) return;
    const byId = new Map();
    const byText = new Map();
    values.forEach((opt) => {
      const optId = Number(opt?.id || 0);
      const optText = String(opt?.value || '').trim();
      if (!optId || !optText) return;
      byId.set(optId, optText);
      byText.set(optText.toLowerCase(), { id: optId, value: optText });
    });
    if (byId.size > 0) {
      lookup.set(attrId, { byId, byText });
    }
  });
  return lookup;
}

function normalizeComparableText(input) {
  return String(input || '')
    .toLowerCase()
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/[^0-9a-z\u0400-\u04ff\u4e00-\u9fff]+/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
}

function tokenizeComparable(input) {
  const text = normalizeComparableText(input);
  if (!text) return [];
  return text.split(' ').filter((x) => x.length > 1);
}

function buildFactCorpus(productFacts) {
  const bag = [];
  const append = (value) => {
    if (value == null) return;
    if (Array.isArray(value)) {
      value.forEach(append);
      return;
    }
    if (typeof value === 'object') {
      Object.values(value).forEach(append);
      return;
    }
    const text = String(value || '').trim();
    if (text) bag.push(text);
  };
  append(productFacts || {});
  const normalized = normalizeComparableText(bag.join(' | '));
  const tokenSet = new Set(tokenizeComparable(normalized));
  return { text: normalized, tokenSet };
}

function collectSimpleKeyValueHints(productFacts) {
  const rows = [];
  const appendRows = (arr) => {
    (Array.isArray(arr) ? arr : []).forEach((item) => {
      const text = String(item || '').trim();
      if (!text) return;
      rows.push(text);
    });
  };
  appendRows(productFacts?.collected_attributes);
  appendRows(productFacts?.collected_detail_points);
  const hints = [];
  rows.forEach((row) => {
    const idx = Math.max(row.indexOf('：'), row.indexOf(':'));
    if (idx <= 0 || idx >= row.length - 1) return;
    const key = row.slice(0, idx).trim();
    const value = row.slice(idx + 1).trim();
    if (!key || !value) return;
    hints.push({
      key,
      keyNorm: normalizeComparableText(key),
      value
    });
  });
  return hints;
}

function pickBestOptionValues(optionList, corpusText, corpusTokenSet, allowMulti = false) {
  const scored = [];
  (Array.isArray(optionList) ? optionList : []).forEach((opt) => {
    const id = Number(opt?.id || 0);
    const value = String(opt?.value || '').trim();
    if (!id || !value) return;
    const norm = normalizeComparableText(value);
    if (!norm) return;
    const tokens = tokenizeComparable(norm);
    let score = 0;
    if (corpusText && corpusText.includes(norm)) score += 12;
    const noSpace = norm.replace(/\s+/g, '');
    if (!score && noSpace && corpusText.replace(/\s+/g, '').includes(noSpace)) score += 9;
    if (tokens.length) {
      let hit = 0;
      tokens.forEach((t) => {
        if (corpusTokenSet.has(t)) hit += 1;
      });
      if (hit) score += (hit / tokens.length) * 8;
    }
    if (score > 0) {
      scored.push({ id, value, score });
    }
  });
  if (!scored.length) return [];
  scored.sort((a, b) => b.score - a.score);
  const top = scored[0];
  if (!allowMulti) return [top];
  const threshold = Math.max(4.5, top.score * 0.55);
  return scored.filter((x) => x.score >= threshold).slice(0, 4);
}

function buildHeuristicAttributeSuggestions(requiredAttrs, optionalCandidates, productFacts) {
  const suggestions = [];
  const target = [...(Array.isArray(requiredAttrs) ? requiredAttrs : []), ...(Array.isArray(optionalCandidates) ? optionalCandidates : [])];
  const unique = new Map();
  target.forEach((x) => {
    const id = Number(x?.id || 0);
    if (id > 0 && !unique.has(id)) unique.set(id, x);
  });
  const all = Array.from(unique.values());
  if (!all.length) return suggestions;

  const corpus = buildFactCorpus(productFacts);
  const kvHints = collectSimpleKeyValueHints(productFacts);
  all.forEach((attr) => {
    const id = Number(attr?.id || 0);
    if (!id) return;
    const optionList = Array.isArray(attr?.values) ? attr.values : [];
    if (optionList.length) {
      const best = pickBestOptionValues(optionList, corpus.text, corpus.tokenSet, !!attr?.isCollection);
      if (!best.length) return;
      suggestions.push({
        id,
        values: best.map((x) => ({
          value: x.value,
          dictionary_value_id: x.id
        }))
      });
      return;
    }
    const keyNorm = normalizeComparableText(`${attr?.name || ''} ${attr?.nameZh || ''}`);
    if (!keyNorm) return;
    const hit = kvHints.find((x) =>
      x.keyNorm && (x.keyNorm.includes(keyNorm) || keyNorm.includes(x.keyNorm)));
    if (!hit || !hit.value) return;
    const value = String(hit.value || '').trim();
    if (!value || value.length > 120) return;
    suggestions.push({
      id,
      values: [{ value }]
    });
  });
  return suggestions;
}

function buildConservativeOptionalCandidates(catalogAttrs, existingById) {
  const all = (Array.isArray(catalogAttrs) ? catalogAttrs : [])
    .map((item) => {
      const id = Number(item?.id || 0);
      if (!id || !!item?.isRequired || existingById.has(id)) return null;
      const name = String(item?.name || '').trim();
      const nameZh = String(item?.nameZh || '').trim();
      const values = Array.isArray(item?.values) ? item.values : [];
      const hasOptions = values.length > 0;
      const key = `${name} ${nameZh}`.toLowerCase();
      let score = 0;
      if (hasOptions) score += 4;
      if (/материал|цвет|пол|тип|стиль|тема|дизайн|размер|длина|вес|страна|бренд|модель|назван|комплект|застеж|камень|покрытие|аудитория|узор|орнамент|матер|组成|材质|颜色|性别|类型|风格|主题|设计|尺寸|长度|重量|国家|品牌|型号|名称|配置|闭合|镶嵌|受众|鞋|尺码|尺寸/.test(key)) {
        score += 2;
      }
      if (/pdf|видео|документ|ссылка|код|barcode|ean|tnved|18\+|схож|海关|链接|代码|条码|视频|文档|合并/.test(key)) {
        score -= 3;
      }
      return {
        id,
        name,
        nameZh,
        isCollection: !!item?.isCollection,
        hasOptions,
        values,
        score
      };
    })
    .filter((x) => x && x.score > 0);

  const optionalWithOptions = all
    .filter((x) => x.hasOptions)
    .sort((a, b) => b.score - a.score)
    .slice(0, 36);
  const optionalText = all
    .filter((x) => !x.hasOptions && x.score >= 3)
    .sort((a, b) => b.score - a.score)
    .slice(0, 18);

  const byId = new Map();
  optionalWithOptions.concat(optionalText).forEach((x) => {
    if (!byId.has(x.id)) byId.set(x.id, x);
  });
  return Array.from(byId.values());
}

function normalizeAiGeneratedAttributes(aiList, allowedAttrIds, attrMetaMap, optionLookup) {
  const resultById = new Map();
  (Array.isArray(aiList) ? aiList : []).forEach((row) => {
    const attrId = normalizeAttributeId(row);
    if (!attrId || !allowedAttrIds.has(attrId)) return;
    const meta = attrMetaMap.get(attrId) || {};
    const optionMeta = optionLookup.get(attrId);
    const rawValues = Array.isArray(row?.values)
      ? row.values
      : (row?.value != null || row?.dictionary_value_id != null || row?.dictionaryValueId != null
        ? [row]
        : []);
    const cleaned = [];
    rawValues.forEach((v) => {
      let dictId = Number(v?.dictionary_value_id ?? v?.dictionaryValueId ?? 0);
      let text = String(v?.value ?? v?.name ?? '').trim();
      if (optionMeta) {
        if (!dictId && text) {
          const hit = optionMeta.byText.get(text.toLowerCase());
          if (hit) {
            dictId = hit.id;
            text = hit.value;
          }
        }
        if (dictId > 0 && optionMeta.byId.has(dictId)) {
          const canonical = optionMeta.byId.get(dictId) || text;
          cleaned.push({
            dictionary_value_id: dictId,
            value: canonical
          });
        }
        return;
      }
      if (text) {
        cleaned.push({ value: text });
      }
    });
    if (!cleaned.length) return;
    const finalValues = meta.isCollection ? cleaned : [cleaned[0]];
    resultById.set(attrId, {
      id: attrId,
      values: finalValues
    });
  });
  return Array.from(resultById.values());
}

async function generateAttributesByAI(options = {}) {
  if (!state.selectedDraft) {
    alert('请先选择草稿');
    return;
  }
  const categoryId = Number(editorEl('draftFieldCategoryId')?.value || 0);
  const typeId = Number(editorEl('draftFieldTypeId')?.value || 0);
  if (!categoryId) {
    setEditorStatus('请先选择类目和末级类目');
    return;
  }

  let apiBase = options.apiBase ?? (el('modelApiBase')?.value?.trim() || '');
  let apiKey = options.apiKey ?? (el('modelApiKey')?.value?.trim() || '');
  let model = options.model ?? (el('modelName')?.value?.trim() || '');
  if (!model) {
    try {
      const settings = await apiRequest('/api/model/settings');
      const fallbackModel = String(settings?.model || '').trim();
      const fallbackApiBase = String(settings?.apiBase || '').trim();
      const fallbackApiKey = String(settings?.apiKey || '').trim();
      if (!model && fallbackModel) model = fallbackModel;
      if (!apiBase && fallbackApiBase) apiBase = fallbackApiBase;
      if (!apiKey && fallbackApiKey) apiKey = fallbackApiKey;
    } catch {
      // keep graceful fallback: deterministic autofill still works without model.
    }
  }
  const canUseModel = !!model;

  if (!options.silent) setEditorStatus('加载类目属性并生成建议中...');
  try {
    const existingAttrText = editorEl('draftFieldAttributes')?.value?.trim() || '';
    let existingAttrs = Array.isArray(draftAutoAttributes) ? draftAutoAttributes : [];
    if (existingAttrText) {
      try {
        const parsedExisting = JSON.parse(existingAttrText);
        if (Array.isArray(parsedExisting)) existingAttrs = parsedExisting;
      } catch {
        // ignore invalid manual json here; build step will still validate later
      }
    }
    existingAttrs = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(existingAttrs, false));

    const attrs = await loadDraftAttributeCatalog({ silent: true, valuesLimit: 30, includeValues: true });
    const requiredAttrs = attrs
      .filter((x) => !!x?.isRequired)
      .map((x) => ({
        id: Number(x.id || 0),
        name: x.name || '',
        nameZh: x.nameZh || '',
        isCollection: !!x.isCollection,
        hasOptions: Array.isArray(x.values) && x.values.length > 0,
        values: Array.isArray(x.values) ? x.values.slice(0, 15) : []
      }))
      .filter((x) => x.id > 0);

    const existingById = new Map();
    existingAttrs.forEach((a) => {
      const id = normalizeAttributeId(a);
      if (id > 0 && hasAttributeValue(a)) existingById.set(id, true);
    });
    const lockedRuleAttrIds = new Set(
      attrs
        .map((x) => Number(x?.id || 0))
        .filter((id) => id > 0 && hasDefaultRuleForAttr(id, typeId))
    );
    const lockedExistingAttrs = existingAttrs.filter((a) => lockedRuleAttrIds.has(normalizeAttributeId(a)));
    const unlockedExistingAttrs = existingAttrs.filter((a) => !lockedRuleAttrIds.has(normalizeAttributeId(a)));
    const missingRequired = requiredAttrs.filter((x) => !existingById.has(x.id) && !lockedRuleAttrIds.has(x.id));
    const optionalCandidates = buildConservativeOptionalCandidates(attrs, existingById)
      .filter((x) => !lockedRuleAttrIds.has(Number(x?.id || 0)));
    if (!missingRequired.length && !optionalCandidates.length) {
      if (!options.silent) setEditorStatus('当前属性已较完整，无需补充生成');
      editorEl('draftFieldAttributes').value = JSON.stringify(existingAttrs, null, 2);
      draftAutoAttributes = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(existingAttrs, false));
      return {
        requiredTotal: requiredAttrs.length,
        filled: requiredAttrs.length,
        missingRequired: []
      };
    }

    const requiredForPrompt = missingRequired.slice(0, 120).map((x) => ({
      id: Number(x.id || 0),
      name: x.name || '',
      nameZh: x.nameZh || '',
      isCollection: !!x.isCollection,
      hasOptions: !!x.hasOptions,
      options: Array.isArray(x.values)
        ? x.values.slice(0, 20).map((v) => ({
          id: Number(v?.id || 0),
          value: String(v?.value || '').trim()
        })).filter((v) => v.id > 0 && v.value)
        : []
    }));
    const optionalForPrompt = optionalCandidates.map((x) => ({
      id: Number(x.id || 0),
      name: x.name || '',
      nameZh: x.nameZh || '',
      isCollection: !!x.isCollection,
      hasOptions: !!x.hasOptions,
      options: Array.isArray(x.values)
        ? x.values.slice(0, 20).map((v) => ({
          id: Number(v?.id || 0),
          value: String(v?.value || '').trim()
        })).filter((v) => v.id > 0 && v.value)
        : []
    }));

    const title = editorEl('draftFieldNameRu')?.value?.trim() || editorEl('draftFieldName')?.value?.trim() || '';
    const description = editorEl('draftFieldDescriptionRu')?.value?.trim() || editorEl('draftFieldDescription')?.value?.trim() || '';
    const tags = parseTagsInput(editorEl('draftFieldTagsRu')?.value || '');
    const payload = parsePayload(state.selectedDraft);
    const collectedRead = readCollectedEditor(payload);
    const collected = collectedRead.collected || {};
    const productFacts = {
      title,
      description,
      tags,
      collected_title: collected.title || '',
      collected_detail_text: collected.detail_text || '',
      collected_detail_points: Array.isArray(collected.detail_points) ? collected.detail_points.slice(0, 8) : [],
      collected_attributes: Array.isArray(collected.attributes) ? collected.attributes.slice(0, 40) : [],
      sku_options: Array.isArray(collected.sku_options) ? collected.sku_options.slice(0, 20) : [],
      category_path: Array.isArray(collected.category_breadcrumb) ? collected.category_breadcrumb.slice(0, 8) : []
    };
    const heuristicGenerated = normalizeAiGeneratedAttributes(
      buildHeuristicAttributeSuggestions(missingRequired, optionalCandidates, productFacts),
      new Set([
        ...missingRequired.map((x) => x.id),
        ...optionalCandidates.map((x) => x.id)
      ]),
      new Map([
        ...requiredAttrs.map((x) => [x.id, { isCollection: !!x.isCollection }]),
        ...optionalCandidates.map((x) => [x.id, { isCollection: !!x.isCollection }])
      ]),
      buildAttrOptionLookup(attrs)
    );

    let aiGenerated = [];
    if (canUseModel) {
      const prompt =
        '你是 Ozon 上架属性助手。基于商品信息和属性列表，生成可提交 attributes JSON 数组。\\n' +
        '只输出 JSON，不要解释。格式：{"attributes":[{"id":123,"values":[{"value":"..."},{"dictionary_value_id":1,"value":"..."}]}]}。\\n' +
        '要求：\\n' +
        '1) 只允许输出“待补全必填属性”与“保守可选属性候选”中的 id，不能输出其他 id；\\n' +
        '2) 不能覆盖已存在值，仅生成缺失值；\\n' +
        '3) 对“保守可选属性候选”必须谨慎：只有信息明确时才填，不确定就跳过；\\n' +
        '4) 对有 options 的属性，必须从给定 options 里选，并填写 dictionary_value_id；不要杜撰选项；\\n' +
        '5) 对文本属性，不要编造参数；无明确信息就跳过；\\n' +
        '6) #Хештеги(id=23171)使用 #开头、空格分隔、词内下划线。\\n' +
        `商品事实: ${JSON.stringify(productFacts)}\\n` +
        `待补全必填属性列表: ${JSON.stringify(requiredForPrompt)}\\n` +
        `保守可选属性候选: ${JSON.stringify(optionalForPrompt)}`;

      const modelResp = await apiRequest('/api/model/chat', {
        method: 'POST',
        body: { apiBase, apiKey, model, prompt }
      });
      const parsedPack = parseAttributeAiRawArray(modelResp?.output || '');
      if (!Array.isArray(parsedPack.list) || parsedPack.list.length === 0) {
        showReadonlyTextDialog('属性AI原始返回', parsedPack.raw);
        throw new Error('模型未返回可解析的 attributes 内容');
      }
      const allowedIds = new Set([
        ...missingRequired.map((x) => x.id),
        ...optionalCandidates.map((x) => x.id)
      ]);
      const attrMetaMap = new Map();
      requiredAttrs.forEach((x) => {
        attrMetaMap.set(x.id, { isCollection: !!x.isCollection });
      });
      optionalCandidates.forEach((x) => {
        attrMetaMap.set(x.id, { isCollection: !!x.isCollection });
      });
      const optionLookup = buildAttrOptionLookup(attrs);
      aiGenerated = normalizeAiGeneratedAttributes(parsedPack.list, allowedIds, attrMetaMap, optionLookup);
    } else if (!options.silent) {
      setEditorStatus('未读取到模型名称，已切换为保守补全模式（先补齐剩余必填）');
    }
    const generatedMerged = mergeAttributesById(heuristicGenerated, aiGenerated);
    const mergedAttrs = mergeAttributesById(unlockedExistingAttrs, generatedMerged);

    // Final deterministic pass: fill still-missing required attrs from backend strategy.
    const autofill = await apiRequest('/api/ozon/categories/autofill-required', {
      method: 'POST',
      body: {
        descriptionCategoryId: categoryId,
        typeId: typeId > 0 ? typeId : null,
        modelName: editorEl('draftFieldModelName')?.value?.trim() || '',
        title: editorEl('draftFieldNameRu')?.value?.trim() || editorEl('draftFieldName')?.value?.trim() || '',
        description: editorEl('draftFieldDescriptionRu')?.value?.trim() || editorEl('draftFieldDescription')?.value?.trim() || '',
        tags: parseTagsInput(editorEl('draftFieldTagsRu')?.value || ''),
        attributes: mergedAttrs,
        apiBase,
        apiKey,
        model
      }
    });
    const unlockedFinal = applyBlockedAndEmptyFilter(Array.isArray(autofill?.attributes) ? autofill.attributes : mergedAttrs, false)
      .filter((a) => !lockedRuleAttrIds.has(normalizeAttributeId(a)));
    const withLocked = mergeAttributesById(unlockedFinal, lockedExistingAttrs);
    const finalAttrs = applyGlobalDefaultVisibilityRules(withLocked);
    draftAutoAttributes = finalAttrs;
    editorEl('draftFieldAttributes').value = JSON.stringify(finalAttrs, null, 2);
    renderDraftAttributeFields(draftAttributeCatalog, draftAutoAttributes);
    const missing = Array.isArray(autofill?.missingRequired) ? autofill.missingRequired : [];
    const summary = {
      requiredTotal: Number(autofill?.requiredTotal ?? requiredAttrs.length),
      filled: Number(autofill?.filled ?? Math.max(0, requiredAttrs.length - missing.length)),
      missingRequired: missing
    };
    if (!options.silent) {
      const optionalAddedCount = generatedMerged.filter((x) => !missingRequired.some((r) => r.id === normalizeAttributeId(x))).length;
      const heuristicOnlyCount = heuristicGenerated.filter((x) => !aiGenerated.some((y) => normalizeAttributeId(y) === normalizeAttributeId(x))).length;
      const lockedCount = lockedRuleAttrIds.size;
      if (missing.length) {
        setEditorStatus(`已生成保守属性建议（必填+可选），可选新增 ${optionalAddedCount} 项（启发补全 ${heuristicOnlyCount} 项），默认规则跳过 ${lockedCount} 项；仍缺必填: ${missing.map((x) => x.id).join(', ')}`);
      } else {
        if (canUseModel) {
          setEditorStatus(`已保守生成类目属性：总新增 ${Math.max(0, finalAttrs.length - existingAttrs.length)} 项，其中可选 ${optionalAddedCount} 项（启发补全 ${heuristicOnlyCount} 项），默认规则跳过 ${lockedCount} 项`);
        } else {
          setEditorStatus(`模型未就绪，已完成保守补全：总新增 ${Math.max(0, finalAttrs.length - existingAttrs.length)} 项（启发补全 ${heuristicOnlyCount} 项），默认规则跳过 ${lockedCount} 项`);
        }
      }
    }
    return summary;
  } catch (err) {
    if (!options.silent) setEditorStatus(`属性建议生成失败: ${err.message}`);
    return { error: err.message };
  }
}

async function loadDraftAttributeCatalog(options = {}) {
  const categoryId = Number(editorEl('draftFieldCategoryId')?.value || 0);
  const typeId = Number(editorEl('draftFieldTypeId')?.value || 0);
  if (!categoryId || !typeId) {
    if (!options.silent) setEditorStatus('请先选择类目和末级类目');
    return [];
  }
  if (!options.silent) setEditorStatus('加载类目属性与选项中...');
  try {
    const data = await apiRequest('/api/ozon/catalog/resolver/schema', {
      method: 'POST',
      body: {
        categoryId,
        typeId,
        forceRefresh: options.forceRefresh === true,
        includeValues: options.includeValues !== false
      }
    });
    const items = Array.isArray(data?.items) ? data.items : [];
    const correctedCategoryId = Number(data?.categoryId || 0);
    const correctedTypeId = Number(data?.typeId || 0);
    const corrected = !!data?.corrected
      && correctedCategoryId > 0
      && correctedTypeId > 0
      && (correctedCategoryId !== categoryId || correctedTypeId !== typeId);
    if (corrected) {
      editorEl('draftFieldCategoryId').value = String(correctedCategoryId);
      editorEl('draftFieldTypeId').value = String(correctedTypeId);
      if (state.categoryTree) {
        renderCategorySelects(state.categoryTree, String(correctedCategoryId), String(correctedTypeId));
      }
    }
    const source = String(data?.source || 'empty');
    const sourceLabelMap = {
      local: '本地缓存',
      empty: '空',
      'cache-miss+remote': '在线回填',
      'local+repair': '修复旧缓存',
      'remote+cache': '在线刷新',
      'local+refresh': '本地刷新'
    };
    const countOptionValues = (list) =>
      (Array.isArray(list) ? list : []).reduce((acc, item) => {
        const values = Array.isArray(item?.values) ? item.values : [];
        return acc + values.filter((v) => String(v?.value || '').trim()).length;
      }, 0);

    draftAutoAttributes = applyGlobalDefaultVisibilityRules(applyBlockedAndEmptyFilter(draftAutoAttributes, false));
    editorEl('draftFieldAttributes').value = JSON.stringify(draftAutoAttributes || [], null, 2);
    draftAttributeCatalog = items;
    renderDraftAttributeFields(draftAttributeCatalog, draftAutoAttributes);
    const loadedOptionCount = countOptionValues(items);
    if (!options.silent) {
      const fixText = corrected ? `，已自动修正到 category ${correctedCategoryId} / type ${correctedTypeId}` : '';
      setEditorStatus(`已加载类目属性 ${items.length} 项，选项值 ${loadedOptionCount} 条（${sourceLabelMap[source] || source}）${fixText}`);
    }
    return items;
  } catch (err) {
    if (!options.silent) setEditorStatus(`加载类目属性失败: ${err.message}`);
    return [];
  }
}

async function saveDraftFromEditor(options = {}) {
  if (!state.selectedDraft) return null;
  syncAttributesTextareaFromFields();
  const payload = buildEditorPayload(parsePayload(state.selectedDraft));
  const updated = await apiRequest(`/api/drafts/${state.selectedDraft.id}`, {
    method: 'PUT',
    body: { payload }
  });
  if (updated?.id) {
    state.selectedDraft = updated;
  } else {
    state.selectedDraft = {
      ...state.selectedDraft,
      payload
    };
  }
  if (!options.silent) {
    setEditorStatus('草稿已保存');
  }
  if (options.reloadDrafts !== false) {
    await loadDrafts({ keepEditor: options.keepEditor ?? true });
  }
  return state.selectedDraft;
}

function scheduleDraftAutoSave(delay = 700) {
  if (draftEditorHydrating) return;
  if (!state.selectedDraft) return;
  if (!isViewActive('draft-edit')) return;
  if (draftAutoSaveTimer) clearTimeout(draftAutoSaveTimer);
  draftAutoSaveTimer = setTimeout(() => {
    draftAutoSaveTimer = 0;
    saveDraftFromEditor({ silent: true, keepEditor: true, reloadDrafts: false })
      .then(() => {
        setStatus('draftStatus', '已自动保存');
      })
      .catch((err) => {
        setStatus('draftStatus', `自动保存失败: ${err.message}`);
      });
  }, Math.max(200, Number(delay || 700)));
}

function renderDrafts() {
  renderList('draftList', state.drafts, (draft) => {
    const payload = parsePayload(draft);
    const card = document.createElement('div');
    card.className = 'list-card draft-card';
    const images = getPayloadImages(payload);
    const thumb = document.createElement('img');
    thumb.className = 'draft-thumb';
    thumb.alt = 'draft';
    const firstImage = images[0];
    thumb.src = firstImage ? proxyImageUrl(firstImage) : '/assets/logo.png';
    if (firstImage) {
      thumb.referrerPolicy = 'no-referrer';
      thumb.onerror = () => {
        if (thumb.dataset.fallbackApplied) return;
        thumb.dataset.fallbackApplied = '1';
        thumb.src = firstImage;
      };
    }

    const title = document.createElement('a');
    title.className = 'card-title draft-title-link';
    const sourceUrl = getDraftSourceUrl(payload);
    title.href = sourceUrl || '#';
    title.target = '_blank';
    title.rel = 'noreferrer';
    title.textContent = getDraftTitle(payload) || `草稿 ${draft.id?.slice(0, 6) || ''}`;

    const sub = document.createElement('div');
    sub.className = 'card-sub';
    sub.textContent = `来源: ${payload.source_site || draft.source || 'unknown'} | 状态: ${formatDraftStatusText(draft, payload)}`;

    const row = document.createElement('div');
    row.className = 'card-row';
    row.textContent = `Offer ID: ${getDraftOfferId(payload)} | 价格: ${getDraftPrice(payload)} | 更新时间: ${formatDate(draft.updatedAt || draft.updated_at)}`;

    const tagWrap = document.createElement('div');
    tagWrap.className = 'draft-tags';
    getDraftTags(payload).forEach((tag) => {
      const badge = document.createElement('span');
      badge.className = 'badge';
      badge.textContent = tag;
      tagWrap.appendChild(badge);
    });

    const actions = document.createElement('div');
    actions.className = 'card-row';

    const editBtn = document.createElement('button');
    editBtn.className = 'ghost';
    editBtn.textContent = '编辑';
    editBtn.onclick = () => fillDraftEditor(draft);

    const publishBtn = document.createElement('button');
    publishBtn.textContent = '上架';
    publishBtn.onclick = () => publishDraft(draft.id);

    const delBtn = document.createElement('button');
    delBtn.className = 'danger';
    delBtn.textContent = '删除';
    delBtn.onclick = () => deleteDraft(draft.id);

    actions.append(editBtn, publishBtn, delBtn);

    const content = document.createElement('div');
    content.append(title, sub, row);
    if (tagWrap.childNodes.length) content.appendChild(tagWrap);
    content.appendChild(actions);
    card.append(thumb, content);
    return card;
  });
}
async function publishDraft(id) {
  try {
    setEditorStatus('正在上架...');
    if (state.selectedDraft && state.selectedDraft.id === id) {
      syncAttributesTextareaFromFields();
      await saveDraftFromEditor();
    }
    const published = await apiRequest(`/api/drafts/${id}/publish`, { method: 'POST' });
    if (published?.id) {
      state.selectedDraft = published;
      renderDraftPublishInfo(published);
    }
    await loadDrafts();
    setEditorStatus('上架请求已提交，可点击“刷新官方状态”查看结果');
  } catch (err) {
    setEditorStatus(`上架失败: ${err.message}`);
  }
}

async function refreshDraftStatus() {
  if (!state.selectedDraft) {
    alert('请先选择草稿');
    return;
  }
  try {
    setEditorStatus('查询官方上架状态中...');
    const latest = await apiRequest(`/api/drafts/${state.selectedDraft.id}/status`, { method: 'POST' });
    if (latest?.id) {
      state.selectedDraft = latest;
      fillDraftEditor(latest);
      renderDraftPublishInfo(latest);
    }
    await loadDrafts();
    setEditorStatus('官方状态已更新');
  } catch (err) {
    setEditorStatus(`查询失败: ${err.message}`);
  }
}

async function deleteDraft(id) {
  if (!confirm('确认删除该草稿？')) return;
  try {
    await apiRequest(`/api/drafts/${id}`, { method: 'DELETE' });
    await loadDrafts();
  } catch (err) {
    alert(`删除失败: ${err.message}`);
  }
}

async function loadCategoryTree() {
  const force = el('categoryForceRefresh').checked;
  setStatus('categoryTree', '加载中...');
  try {
    const data = await apiRequest('/api/ozon/categories/tree', {
      method: 'POST',
      body: { forceRefresh: force }
    });
    el('categoryTree').textContent = JSON.stringify(data, null, 2);
  } catch (err) {
    el('categoryTree').textContent = `加载失败: ${err.message}`;
  }
}

async function translateCategories() {
  const names = el('categoryTranslateInput').value
    .split(/\r?\n/)
    .map((name) => name.trim())
    .filter(Boolean);
  if (!names.length) {
    alert('请输入类目名称');
    return;
  }
  try {
    const data = await apiRequest('/api/ozon/categories/translate', {
      method: 'POST',
      body: { names }
    });
    el('categoryTranslateResult').textContent = JSON.stringify(data, null, 2);
  } catch (err) {
    el('categoryTranslateResult').textContent = `加载失败: ${err.message}`;
  }
}

async function loadCategoryAttributes() {
  const categoryId = el('categoryAttrId').value.trim();
  const typeId = el('categoryTypeId').value.trim();
  if (!categoryId) {
    alert('请输入 Category ID');
    return;
  }
  try {
    const data = await apiRequest('/api/ozon/categories/attributes', {
      method: 'POST',
      body: { categoryId, typeId: typeId || null }
    });
    el('categoryAttrResult').textContent = JSON.stringify(data, null, 2);
  } catch (err) {
    el('categoryAttrResult').textContent = `加载失败: ${err.message}`;
  }
}

function bindEvents() {
  navEls.forEach((btn) => {
    btn.addEventListener('click', () => setActiveView(btn.dataset.view));
  });
  quickEls.forEach((btn) => {
    btn.addEventListener('click', () => setActiveView(btn.dataset.jump));
  });
  settingsTabs.forEach((btn) => {
    btn.addEventListener('click', () => setActiveSettings(btn.dataset.settings));
  });

  el('globalRefresh').addEventListener('click', () => initData(true));

  el('accountAddBtn').addEventListener('click', addAccount);
  el('accountRefreshBtn').addEventListener('click', loadAccounts);

  el('modelSaveBtn').addEventListener('click', saveModelSettings);
  el('modelLoadBtn').addEventListener('click', () => {
    loadModels().catch((err) => setStatus('modelStatus', `加载模型失败: ${err.message}`));
  });
  el('modelImageLoadBtn')?.addEventListener('click', () => {
    loadImageModels().catch((err) => setStatus('modelStatus', `加载生图模型失败: ${err.message}`));
  });
  el('modelChatBtn').addEventListener('click', testModelChat);
  el('modelImageBtn')?.addEventListener('click', () => {
    testModelImage().catch((err) => setStatus('modelStatus', `生图测试失败: ${err.message}`));
  });
  el('modelSourceAddBtn')?.addEventListener('click', addModelSource);
  el('imageModelSourceAddBtn')?.addEventListener('click', addImageModelSource);
  el('modelSourceApiBase')?.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    addModelSource();
  });
  el('modelSourceApiKey')?.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    addModelSource();
  });
  el('imageModelSourceApiBase')?.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    addImageModelSource();
  });
  el('imageModelSourceApiKey')?.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    addImageModelSource();
  });
  el('catalogWarehouseSyncBtn')?.addEventListener('click', () => {
    if (!confirm('确认开始“同步类目与属性结构”吗？将从上次进度继续执行。')) return;
    startCatalogWarehouseSync().catch((err) => setWarehouseStatus(`类目结构同步启动失败: ${err.message}`));
  });
  el('catalogWarehouseValueResyncBtn')?.addEventListener('click', () => {
    if (!confirm('确认开始“补采在线属性可选值”吗？这会清空当前属性值缓存和命中统计，然后重新采集。')) return;
    restartCatalogWarehouseValueSync().catch((err) => setWarehouseStatus(`在线属性值采集启动失败: ${err.message}`));
  });
  el('catalogAttrZhCleanBtn')?.addEventListener('click', () => {
    if (!confirm('确认批量清洗脏属性中文映射吗？这会删除被误写成俄文或无效值的属性中文映射。')) return;
    cleanDirtyAttributeZhMappings().catch((err) => setAttrZhCleanStatus(`脏属性中文映射清洗失败: ${err.message}`));
  });
  el('catalogZhBackfillBtn')?.addEventListener('click', () => {
    if (!confirm('确认开始“翻译本地缓存为中文”吗？将使用当前模型设置翻译本地类目、属性和可选值。')) return;
    startLocalZhBackfill().catch((err) => setLocalZhBackfillStatus(`本地中文翻译启动失败: ${err.message}`));
  });
  el('catalogWarehouseStatsBtn')?.addEventListener('click', () => {
    loadCatalogWarehouseStats().catch((err) => {
      const cards = el('catalogWarehouseStatsCards');
      const output = el('catalogWarehouseStatsOutput');
      if (cards) cards.innerHTML = '<div class="stats-empty">读取缓存概览失败。</div>';
      if (output) output.textContent = `统计失败: ${err.message}`;
    });
  });
  el('defaultRuleToggleBtn')?.addEventListener('click', () => {
    defaultRuleExpanded = !defaultRuleExpanded;
    updateDefaultRuleCollapseUi();
  });
  editorEl('draftRichContentToggleBtn')?.addEventListener('click', () => {
    richContentExpanded = !richContentExpanded;
    updateRichContentCollapseUi();
  });
  editorEl('draftAttrFieldsToggleBtn')?.addEventListener('click', () => {
    attrFieldsExpanded = !attrFieldsExpanded;
    updateAttrFieldsCollapseUi();
  });
  el('defaultRuleClearBtn')?.addEventListener('click', () => {
    if (!globalDefaultValueMap.size && !scopedDefaultValueMap.size) return;
    if (!confirm('确认清空全部默认值规则吗（含全局和类目规则）？')) return;
    if (!confirm('二次确认：该操作不可撤销，确定继续清空吗？')) return;
    globalDefaultValueMap.clear();
    scopedDefaultValueMap.clear();
    saveBlockedAttributeSettings().catch((err) => {
      setStatus('draftStatus', `清空默认规则失败: ${err.message}`);
      setStatus('modelStatus', `清空默认规则失败: ${err.message}`);
      setStatus('defaultRuleStatus', `清空失败: ${err.message}`);
    });
  });
  el('defaultValueMapList')?.addEventListener('click', (event) => {
    const target = event.target;
    if (!(target instanceof HTMLElement)) return;
    const btn = target.closest('.default-rule-remove');
    if (!btn) return;
    const scope = String(btn.dataset.scope || 'global').trim();
    const typeId = Number(btn.dataset.typeId || 0);
    const attrId = Number(btn.dataset.attrId || 0);
    if (!attrId) return;
    removeGlobalDefaultRule(attrId, scope, typeId).catch((err) => {
      setStatus('defaultRuleStatus', `删除规则失败: ${err.message}`);
    });
  });

  el('orderLoad').addEventListener('click', () => loadOrders(false));
  el('orderNext').addEventListener('click', () => loadOrders(true));

  el('productLoad').addEventListener('click', () => loadProducts(false));
  el('productMore').addEventListener('click', () => loadProducts(true));
  el('productReset').addEventListener('click', () => loadProducts(false, true));

  el('draftReload').addEventListener('click', () => loadDrafts({ keepEditor: false }));
  el('draftSave').addEventListener('click', () => {
    saveDraftFromEditor().catch((err) => setEditorStatus(`保存失败: ${err.message}`));
  });
  el('draftAIGenerate').addEventListener('click', () => {
    generateDraftByAI().catch((err) => setEditorStatus(`AI 生成失败: ${err.message}`));
  });
  el('draftPublish').addEventListener('click', () => {
    if (state.selectedDraft) publishDraft(state.selectedDraft.id);
  });
  el('draftStatusRefresh').addEventListener('click', () => {
    refreshDraftStatus().catch((err) => setEditorStatus(`查询失败: ${err.message}`));
  });
  el('draftDelete').addEventListener('click', () => {
    if (state.selectedDraft) deleteDraft(state.selectedDraft.id);
  });
  el('openBlockedSettingsBtn')?.addEventListener('click', () => {
    setActiveView('drafts');
    el('defaultValueMapList')?.scrollIntoView({ behavior: 'smooth', block: 'center' });
  });

  editorEl('draftFieldName')?.addEventListener('input', updateRuZhPreview);
  editorEl('draftFieldDescription')?.addEventListener('input', updateRuZhPreview);
  editorEl('draftFieldTags')?.addEventListener('input', updateRuZhPreview);

  editorEl('draftCategoryDisplay')?.addEventListener('click', async (event) => {
    event.stopPropagation();
    state.categoryPanelOpen = !state.categoryPanelOpen;
    if (state.categoryPanelOpen && !state.categoryTree) {
      setEditorStatus('加载类目树...');
      try {
        await loadDraftCategoryTree();
        setEditorStatus('类目树已加载');
      } catch (err) {
        setEditorStatus(`类目树加载失败: ${err.message}`);
      }
    }
    renderCategorySelects(
      state.categoryTree,
      editorEl('draftFieldCategoryId')?.value || null,
      editorEl('draftFieldTypeId')?.value || null
    );
  });
  editorEl('draftCategoryPicker')?.addEventListener('mousedown', (event) => {
    event.stopPropagation();
  });
  editorEl('draftCategoryPicker')?.addEventListener('click', (event) => {
    event.stopPropagation();
  });
  editorEl('draftCategorySelects')?.addEventListener('mousedown', (event) => {
    event.stopPropagation();
  });
  editorEl('draftCategorySelects')?.addEventListener('click', (event) => {
    event.stopPropagation();
  });
  editorEl('draftAttrFields')?.addEventListener('change', () => {
    syncAttributesTextareaFromFields();
    scheduleDraftAutoSave(300);
  });
  editorEl('draftAttrFields')?.addEventListener('input', () => {
    syncAttributesTextareaFromFields();
    scheduleDraftAutoSave(700);
  });

  document.addEventListener('click', (event) => {
    if (activeAttrOptionRow) {
      const activeWrap = activeAttrOptionRow.querySelector('.attr-option-list');
      const clickedInsideActiveOptions = !!(activeWrap && activeWrap.contains(event.target));
      if (!clickedInsideActiveOptions) {
        if (activeWrap) activeWrap.style.display = 'none';
        activeAttrOptionRow = null;
      }
    }
    if (activeDefaultScopeMenu) {
      const host = activeDefaultScopeMenu.closest('.attr-default-action');
      if (!host || !host.contains(event.target)) {
        activeDefaultScopeMenu.style.display = 'none';
        activeDefaultScopeMenu = null;
      }
    }
    const picker = editorEl('draftCategoryPicker');
    if (!picker) return;
    if (!picker.contains(event.target)) {
      if (state.categoryPanelOpen) {
        state.categoryPanelOpen = false;
        renderCategorySelects(
          state.categoryTree,
          editorEl('draftFieldCategoryId')?.value || null,
          editorEl('draftFieldTypeId')?.value || null
        );
      }
    }
  });

  // category tree is auto-loaded when opening editor
  el('draftBack').addEventListener('click', () => {
    setActiveView('drafts');
  });
  const imageInput = editorEl('draftImageUrlInput');
  const imageAddBtn = editorEl('draftImageAddBtn');
  const addImage = () => {
    const url = unproxyImageUrl(imageInput.value.trim());
    if (!url) return;
    draftImages = normalizeImageUrls([...draftImages, url]);
    imageInput.value = '';
    renderDraftImages();
  };
  imageAddBtn.addEventListener('click', addImage);
  imageInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      addImage();
    }
  });
  const richInput = editorEl('draftRichImageUrlInput');
  const richAddBtn = editorEl('draftRichImageAddBtn');
  const addRichImage = () => {
    const url = unproxyImageUrl(String(richInput?.value || '').trim());
    if (!url) return;
    draftRichImages = normalizeImageUrls([...draftRichImages, url]);
    if (richInput) richInput.value = '';
    renderDraftRichImages();
    syncRichJsonFromImageList();
  };
  richAddBtn?.addEventListener('click', addRichImage);
  richInput?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      addRichImage();
    }
  });
  editorEl('draftFieldRichContentJson')?.addEventListener('input', () => {
    syncRichImagesFromEditorText();
  });
  el('categoryLoad')?.addEventListener('click', loadCategoryTree);
  el('categoryTranslateBtn')?.addEventListener('click', translateCategories);
  el('categoryAttrBtn')?.addEventListener('click', loadCategoryAttributes);
}

async function initData(full = false) {
  await Promise.all([loadHealth(), loadCurrentAccount(), loadAccounts(), loadDrafts(), loadBlockedAttributeSettings(), loadLocalTranslationMap()]);
  if (full) {
    state.settingsLoaded.model = false;
    state.settingsLoaded.data = false;
    if (isViewActive('settings')) {
      await ensureSettingsDataLoaded(getActiveSettingsTab(), true);
    }
  }
}

async function loadLocalTranslationMap() {
  try {
    const data = await apiRequest('/api/ozon/local/translations');
    const items = data?.items && typeof data.items === 'object' ? data.items : {};
    const cache = state.translationCache || {};
    Object.entries(items).forEach(([k, v]) => {
      const key = String(k || '').trim();
      const value = String(v || '').trim();
      if (!key || !value) return;
      if (!hasChineseText(value)) return;
      cache[key] = value;
    });
    state.translationCache = cache;
  } catch {
    // ignore local translation map failures
  }
}

document.addEventListener('DOMContentLoaded', async () => {
  bindEvents();
  updateRichContentCollapseUi();
  updateAttrFieldsCollapseUi();
  const initialHash = String(window.location.hash || '').replace(/^#/, '').trim();
  setActiveView(availableViews.has(initialHash) ? initialHash : 'drafts');
  setActiveSettings('accounts');
  const today = new Date();
  const from = new Date(today);
  from.setDate(from.getDate() - 7);
  el('orderDateFrom').value = from.toISOString().slice(0, 10);
  el('orderDateTo').value = today.toISOString().slice(0, 10);
  await initData();
});
