const qs = new URLSearchParams(window.location.search);
const draftId = qs.get('id');

const el = (id) => document.getElementById(id);

const statusEl = el('editStatus');

function setStatus(text, type = '') {
  statusEl.textContent = text;
  statusEl.className = `edit-status ${type}`.trim();
}

async function apiRequest(path, options = {}) {
  const config = {
    method: options.method || 'GET',
    headers: { 'Content-Type': 'application/json' }
  };
  if (options.body !== undefined) config.body = JSON.stringify(options.body);

  const res = await fetch(path, config);
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  if (!res.ok) {
    const msg = data && data.error ? data.error : res.statusText;
    throw new Error(msg || 'request_failed');
  }
  return data;
}

function parsePayload(item) {
  if (!item) return {};
  if (item.payload) return item.payload;
  if (item.payloadJson) {
    try { return JSON.parse(item.payloadJson); } catch { return {}; }
  }
  return {};
}

function linesToArray(text) {
  return String(text || '')
    .split(/\r?\n/)
    .map((x) => x.trim())
    .filter(Boolean);
}

function arrayToLines(arr) {
  return (Array.isArray(arr) ? arr : []).join('\n');
}

function parseTags(text) {
  return String(text || '')
    .split(/[，,、|/;；\n\t ]+/)
    .map((x) => x.trim())
    .filter(Boolean);
}

function fillForm(draft, payload) {
  const ozon = payload.ozon_item || {};
  const title = ozon.name || payload.title_zh || payload.title || payload.title_raw || '';
  const description = ozon.description || payload.description_zh || payload.description || payload.description_raw || '';
  const images = ozon.images || payload.images || (payload.images_selected || []).map((x) => x?.url).filter(Boolean) || [];

  el('editTitle').textContent = title ? `草稿编辑：${title}` : '草稿编辑';
  el('editSub').textContent = `草稿 ID: ${draft.id} | 状态: ${draft.status || 'draft'}`;

  el('fieldName').value = title;
  el('fieldOfferId').value = ozon.offer_id || payload.offer_id || draft.id || '';
  el('fieldPrice').value = ozon.price || payload.price || payload.price_raw || '';
  el('fieldCurrency').value = ozon.currency_code || payload.currency_code || 'CNY';
  el('fieldVat').value = ozon.vat || payload.vat || '0';
  el('fieldDescription').value = description;
  el('fieldTags').value = (payload.tags_zh || payload.tags || []).join(', ');

  el('fieldCategoryId').value = ozon.description_category_id || payload.description_category_id || '';
  el('fieldTypeId').value = ozon.type_id || payload.type_id || '';
  el('fieldBarcode').value = ozon.barcode || payload.barcode || '';
  el('fieldDepth').value = ozon.depth || '';
  el('fieldWidth').value = ozon.width || '';
  el('fieldHeight').value = ozon.height || '';
  el('fieldWeight').value = ozon.weight || '';

  el('fieldImages').value = arrayToLines(images);
  el('fieldAttributes').value = JSON.stringify(ozon.attributes || [], null, 2);
  el('fieldRaw').value = JSON.stringify(payload, null, 2);

  const sourceUrl = payload.page_url || payload.source_url || payload.url || '';
  const sourceBtn = el('sourceBtn');
  if (sourceUrl) {
    sourceBtn.href = sourceUrl;
    sourceBtn.style.display = 'inline-flex';
  } else {
    sourceBtn.href = '#';
    sourceBtn.style.display = 'none';
  }
}

function buildPayload(originalPayload) {
  const images = linesToArray(el('fieldImages').value);
  const tags = parseTags(el('fieldTags').value);

  let attributes = [];
  try {
    const parsed = JSON.parse(el('fieldAttributes').value || '[]');
    attributes = Array.isArray(parsed) ? parsed : [];
  } catch (err) {
    throw new Error('属性 JSON 格式错误');
  }

  const parseNumber = (v) => {
    const num = Number(String(v || '').trim());
    return Number.isFinite(num) ? num : null;
  };

  const categoryId = parseNumber(el('fieldCategoryId').value);
  const typeId = parseNumber(el('fieldTypeId').value);

  const ozonItem = {
    offer_id: el('fieldOfferId').value.trim(),
    name: el('fieldName').value.trim(),
    description: el('fieldDescription').value.trim(),
    price: el('fieldPrice').value ? String(el('fieldPrice').value).trim() : undefined,
    currency_code: el('fieldCurrency').value.trim() || 'CNY',
    vat: el('fieldVat').value.trim() || '0',
    barcode: el('fieldBarcode').value.trim() || undefined,
    description_category_id: categoryId ?? undefined,
    type_id: typeId ?? undefined,
    depth: parseNumber(el('fieldDepth').value),
    width: parseNumber(el('fieldWidth').value),
    height: parseNumber(el('fieldHeight').value),
    weight: parseNumber(el('fieldWeight').value),
    images,
    attributes
  };

  const payload = { ...originalPayload };
  payload.title_zh = ozonItem.name || payload.title_zh || payload.title || '';
  payload.description_zh = ozonItem.description || payload.description_zh || payload.description || '';
  payload.tags_zh = tags;
  payload.tags = tags;
  payload.images = images;
  payload.images_selected = images.map((url) => ({ url }));
  payload.primary_image = images[0] || payload.primary_image || '';
  payload.ozon_item = ozonItem;

  return payload;
}

let currentDraft = null;
let currentPayload = null;

async function loadDraft() {
  if (!draftId) {
    setStatus('缺少草稿 ID', 'error');
    return;
  }
  setStatus('正在加载草稿...');
  const data = await apiRequest(`/api/drafts/${draftId}`);
  currentDraft = data;
  currentPayload = parsePayload(data);
  fillForm(data, currentPayload);
  setStatus('草稿已加载');
}

async function saveDraft({ redirect = false } = {}) {
  if (!currentDraft) return;
  const payload = buildPayload(currentPayload || {});
  await apiRequest(`/api/drafts/${currentDraft.id}`, {
    method: 'PUT',
    body: { payload }
  });
  currentPayload = payload;
  el('fieldRaw').value = JSON.stringify(payload, null, 2);
  setStatus('草稿已保存', 'success');
  if (redirect) {
    setTimeout(() => {
      window.location.href = '/index.html#drafts';
    }, 300);
  }
}

async function publishDraft() {
  if (!currentDraft) return;
  setStatus('正在上架...');
  await apiRequest(`/api/drafts/${currentDraft.id}/publish`, { method: 'POST' });
  setStatus('上架请求已提交', 'success');
}

el('saveBtn').addEventListener('click', () => {
  saveDraft({ redirect: true }).catch((err) => setStatus(`保存失败: ${err.message}`, 'error'));
});

el('publishBtn').addEventListener('click', () => {
  publishDraft().catch((err) => setStatus(`上架失败: ${err.message}`, 'error'));
});

el('reloadBtn').addEventListener('click', () => {
  loadDraft().catch((err) => setStatus(`加载失败: ${err.message}`, 'error'));
});

el('backBtn').addEventListener('click', () => {
  window.location.href = '/index.html#drafts';
});

loadDraft().catch((err) => setStatus(`加载失败: ${err.message}`, 'error'));
