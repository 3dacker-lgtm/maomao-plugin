const DEFAULT_API_BASE = "https://timesniper.club/v1";
const DEFAULT_API_KEY = "sk-wn1otkHTMN03IBDte49KmSlRKzj6QLXLrT14sgM4Jdh8kXG5";
const DEFAULT_MODEL = "gpt-5.1-codex";

const el = {
  apiBase: document.getElementById("apiBase"),
  apiKey: document.getElementById("apiKey"),
  modelSelect: document.getElementById("modelSelect"),
  model: document.getElementById("model"),
  testConnBtn: document.getElementById("testConnBtn"),
  loadDebugBtn: document.getElementById("loadDebugBtn"),
  chatIn: document.getElementById("chatIn"),
  chatSendBtn: document.getElementById("chatSendBtn"),
  chatOut: document.getElementById("chatOut"),
  saveSettingsBtn: document.getElementById("saveSettingsBtn"),
  resetDefaultsBtn: document.getElementById("resetDefaultsBtn"),
  pollBtn: document.getElementById("pollBtn"),
  collectBtn: document.getElementById("collectBtn"),
  openWebuiBtn: document.getElementById("openWebuiBtn"),
  runBtn: document.getElementById("runBtn"),
  optimizeBtn: document.getElementById("optimizeBtn"),
  submitDraftBtn: document.getElementById("submitDraftBtn"),
  saveBtn: document.getElementById("saveBtn"),
  saveRuImageBtn: document.getElementById("saveRuImageBtn"),
  selectAllBtn: document.getElementById("selectAllBtn"),
  clearBtn: document.getElementById("clearBtn"),
  titleZhOut: document.getElementById("titleZhOut"),
  titleRuOut: document.getElementById("titleRuOut"),
  tagsZhOut: document.getElementById("tagsZhOut"),
  tagsRuOut: document.getElementById("tagsRuOut"),
  descZhOut: document.getElementById("descZhOut"),
  descRuOut: document.getElementById("descRuOut"),
  debugOut: document.getElementById("debugOut"),
  status: document.getElementById("status"),
  imageList: document.getElementById("imageList"),
  imgCount: document.getElementById("imgCount")
};

let latestRawData = null;
let modelProbeTimer = null;

function setStatus(text, type = "") {
  el.status.textContent = text;
  el.status.className = `status ${type}`.trim();
}

function sendToBackground(message) {
  return new Promise((resolve) => chrome.runtime.sendMessage(message, resolve));
}

function sendToTab(tabId, message) {
  return new Promise((resolve) => chrome.tabs.sendMessage(tabId, message, resolve));
}

async function getActiveTab() {
  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  return tabs[0];
}

function applyDefaultSettings() {
  el.apiBase.value = DEFAULT_API_BASE;
  el.apiKey.value = DEFAULT_API_KEY;
  el.model.value = DEFAULT_MODEL;
  setModelOptions([], DEFAULT_MODEL);
}

function setModelOptions(models, preferredModel = "") {
  const list = Array.isArray(models) ? models : [];
  const selectedModel = (preferredModel || el.model.value || "").trim();

  el.modelSelect.innerHTML = "";

  if (!list.length) {
    const placeholder = document.createElement("option");
    placeholder.value = "";
    placeholder.textContent = "No models detected yet";
    el.modelSelect.appendChild(placeholder);
  } else {
    for (const model of list) {
      const option = document.createElement("option");
      option.value = model;
      option.textContent = model;
      el.modelSelect.appendChild(option);
    }
  }

  const manualOption = document.createElement("option");
  manualOption.value = "__manual__";
  manualOption.textContent = "Manual input";
  el.modelSelect.appendChild(manualOption);

  if (selectedModel && list.includes(selectedModel)) {
    el.modelSelect.value = selectedModel;
    el.model.value = selectedModel;
    return;
  }

  if (selectedModel && !list.includes(selectedModel)) {
    el.modelSelect.value = "__manual__";
    return;
  }

  if (list.length) {
    el.modelSelect.value = list[0];
    el.model.value = list[0];
  } else {
    el.modelSelect.value = "__manual__";
  }
}

async function probeModels({ silent = false } = {}) {
  const apiBase = el.apiBase.value.trim();
  const apiKey = el.apiKey.value.trim();
  if (!apiBase || !apiKey) {
    setModelOptions([], el.model.value.trim());
    return;
  }

  if (!silent) {
    setStatus("正在检测可用模型...");
  }

  const result = await sendToBackground({
    type: "listModels",
    payload: { apiBase, apiKey }
  });

  if (!result?.ok) {
    setModelOptions([], el.model.value.trim());
    setStatus(`模型检测失败: ${result?.error || "unknown error"}`, "error");
    return;
  }

  const models = result.payload?.models || [];
  setModelOptions(models, el.model.value.trim());
  if (!silent) {
    setStatus(`已加载 ${models.length} 个模型`, "success");
  }
}

function scheduleProbeModels() {
  if (modelProbeTimer) clearTimeout(modelProbeTimer);
  modelProbeTimer = setTimeout(() => {
    probeModels({ silent: true }).catch(() => {
      // errors are handled in probeModels
    });
  }, 500);
}

async function loadSettings() {
  const result = await sendToBackground({ type: "getSettings" });
  if (!result?.ok) {
    applyDefaultSettings();
    return;
  }

  el.apiBase.value = result.payload.apiBase || DEFAULT_API_BASE;
  el.apiKey.value = result.payload.apiKey || DEFAULT_API_KEY;
  el.model.value = result.payload.model || DEFAULT_MODEL;
  await probeModels({ silent: true });
}

async function saveSettings() {
  const modelFromSelect = el.modelSelect.value;
  const modelFromInput = el.model.value.trim();
  const finalModel = (modelFromSelect && modelFromSelect !== "__manual__" ? modelFromSelect : modelFromInput) || DEFAULT_MODEL;

  const result = await sendToBackground({
    type: "saveSettings",
    payload: {
      apiBase: el.apiBase.value.trim(),
      apiKey: el.apiKey.value.trim(),
      model: finalModel
    }
  });

  setStatus(result?.ok ? "模型设置已保存" : "保存设置失败", result?.ok ? "success" : "error");
}

async function testConnection() {
  const apiBase = el.apiBase.value.trim();
  const apiKey = el.apiKey.value.trim();
  if (!apiBase || !apiKey) {
    setStatus("请先填写调用地址和密钥", "error");
    return;
  }

  setStatus("正在测试连接...");
  const listResult = await sendToBackground({
    type: "listModels",
    payload: { apiBase, apiKey }
  });

  if (!listResult?.ok) {
    setStatus(`模型列表请求失败: ${listResult?.error || "unknown error"}`, "error");
    return;
  }

  const models = listResult.payload?.models || [];
  setModelOptions(models, el.model.value.trim());

  const picked = (el.modelSelect.value && el.modelSelect.value !== "__manual__" ? el.modelSelect.value : el.model.value.trim()) || models[0];
  if (!picked) {
    setStatus("地址和密钥可连接，但没有可用模型", "error");
    return;
  }

  const pingResult = await sendToBackground({
    type: "testConnection",
    payload: { apiBase, apiKey, model: picked }
  });

  if (!pingResult?.ok) {
    setStatus(`连接失败: ${pingResult?.error || "unknown error"}`, "error");
    return;
  }

  const wire = pingResult.payload?.wire_api || "unknown";
  const preview = pingResult.payload?.preview || "(empty)";
  setStatus(`连接成功: ${picked} | ${wire} | ${preview}`, "success");
}

async function loadDebugDump() {
  const result = await sendToBackground({ type: "getLastDebugIO" });
  if (!result?.ok) {
    setStatus("读取调试信息失败", "error");
    return;
  }
  if (!result.payload) {
    el.debugOut.value = "暂无调试数据，请先执行一次“抓取并生成”或“测试连接”。";
    setStatus("暂无可读取的请求/响应", "error");
    return;
  }
  el.debugOut.value = JSON.stringify(result.payload, null, 2);
  setStatus("已加载最近一次请求/响应", "success");
}

async function chatTest() {
  const text = el.chatIn.value.trim();
  if (!text) {
    setStatus("请先输入测试内容", "error");
    return;
  }

  el.chatOut.value = "";
  setStatus("正在发送测试消息...");
  const result = await sendToBackground({
    type: "chatTest",
    payload: {
      text,
      apiBase: el.apiBase.value.trim(),
      apiKey: el.apiKey.value.trim(),
      model: (el.modelSelect.value && el.modelSelect.value !== "__manual__") ? el.modelSelect.value : el.model.value.trim()
    }
  });

  if (!result?.ok) {
    setStatus(`聊天测试失败: ${result?.error || "unknown error"}`, "error");
    return;
  }

  el.chatOut.value = result.payload?.text || "";
  setStatus("聊天测试成功", "success");
}

function renderImages(urls) {
  el.imageList.innerHTML = "";
  const safeUrls = Array.isArray(urls) ? urls : [];
  el.imgCount.textContent = `${safeUrls.length}`;

  safeUrls.forEach((url, index) => {
    const item = document.createElement("label");
    item.className = "image-item";

    const checkbox = document.createElement("input");
    checkbox.type = "checkbox";
    checkbox.dataset.url = url;
    checkbox.checked = index < Math.min(8, safeUrls.length);

    const text = document.createElement("span");
    text.className = "muted";
    text.textContent = `图片 ${index + 1}`;

    const img = document.createElement("img");
    img.src = url;
    img.loading = "lazy";
    img.referrerPolicy = "no-referrer";

    item.appendChild(checkbox);
    item.appendChild(text);
    item.appendChild(img);
    el.imageList.appendChild(item);
  });
}

function getSelectedImageUrls() {
  return Array.from(el.imageList.querySelectorAll("input[type='checkbox']:checked"))
    .map((cb) => cb.dataset.url)
    .filter(Boolean);
}

function parseTagsInput(text) {
  return String(text || "")
    .split(/[，,、|/;；\n\t ]+/)
    .map((s) => s.trim())
    .filter(Boolean);
}

function toKvPairs(lines) {
  const rows = Array.isArray(lines) ? lines : [];
  const result = [];
  for (const raw of rows) {
    const line = String(raw || "").trim();
    if (!line) continue;
    const idx = line.search(/[:：]/);
    if (idx <= 0) continue;
    const key = line.slice(0, idx).trim();
    const value = line.slice(idx + 1).trim();
    if (!key || !value) continue;
    result.push({ key, value });
    if (result.length >= 120) break;
  }
  return result;
}

function buildCollected1688(rawData) {
  const attributes = Array.isArray(rawData?.attributes) ? rawData.attributes : [];
  const detailPoints = Array.isArray(rawData?.detailPoints) ? rawData.detailPoints : [];
  const textBlocks = Array.isArray(rawData?.textBlocks) ? rawData.textBlocks : [];
  const detailText = detailPoints.join("\n").trim() || textBlocks.join("\n").slice(0, 6000);

  return {
    source_site: rawData?.sourceSite || "1688",
    collected_at: rawData?.collectedAt || new Date().toISOString(),
    page_url: rawData?.pageUrl || "",
    title: String(rawData?.title || "").trim(),
    price: String(rawData?.price || "").trim(),
    price_range: String(rawData?.priceRange || "").trim(),
    shop_name: String(rawData?.shopName || "").trim(),
    shop_url: String(rawData?.shopUrl || "").trim(),
    category_breadcrumb: Array.isArray(rawData?.categoryBreadcrumb) ? rawData.categoryBreadcrumb : [],
    min_order_qty: String(rawData?.minOrderQty || "").trim(),
    unit: String(rawData?.unit || "").trim(),
    freight_info: String(rawData?.freightInfo || "").trim(),
    attributes,
    sku_options: Array.isArray(rawData?.skuOptions) ? rawData.skuOptions : [],
    detail_points: detailPoints,
    detail_text: detailText,
    detail_html_snippet: String(rawData?.detailHtmlSnippet || ""),
    meta_description: String(rawData?.metaDescription || "").trim(),
    video_urls: Array.isArray(rawData?.videoUrls) ? rawData.videoUrls : [],
    image_urls: Array.isArray(rawData?.imageUrls) ? rawData.imageUrls : [],
    text_blocks: textBlocks,
    script_snippets: Array.isArray(rawData?.scriptSnippets) ? rawData.scriptSnippets : [],
    guessed_kv: toKvPairs([...attributes, ...textBlocks])
  };
}

function fillGenerated(payload) {
  el.titleZhOut.value = payload.title_zh || "";
  el.titleRuOut.value = payload.title_ru || "";
  el.tagsZhOut.value = (payload.tags_zh || []).join(", ");
  el.tagsRuOut.value = (payload.tags_ru || []).join(" ");
  el.descZhOut.value = payload.description_zh || "";
  el.descRuOut.value = payload.description_ru || "";
}

function buildDraftPayload(rawData) {
  const imagesAll = Array.isArray(rawData?.imageUrls) ? rawData.imageUrls : [];
  const imagesSelected = getSelectedImageUrls();
  const detailPoints = Array.isArray(rawData?.detailPoints) ? rawData.detailPoints : [];
  const attributes = Array.isArray(rawData?.attributes) ? rawData.attributes : [];
  const collected1688 = buildCollected1688(rawData);
  const title = String(rawData?.title || "").trim();
  const metaDescription = String(rawData?.metaDescription || "").trim();
  const descriptionRaw = detailPoints.join("\n").trim() || metaDescription;
  const primaryImage = imagesSelected[0] || imagesAll[0] || "";

  const titleZh = el.titleZhOut.value.trim() || title;
  const titleRu = el.titleRuOut.value.trim();
  const tagsZh = parseTagsInput(el.tagsZhOut.value);
  const tagsRu = parseTagsInput(el.tagsRuOut.value);
  const descZh = el.descZhOut.value.trim() || descriptionRaw;
  const descRu = el.descRuOut.value.trim();

  return {
    source: "1688",
    source_site: rawData?.sourceSite || "1688",
    page_url: rawData?.pageUrl || "",
    title_raw: title,
    title_zh: titleZh,
    title_ru: titleRu,
    title: titleZh || title,
    price_raw: rawData?.price || "",
    description_raw: descriptionRaw,
    description_zh: descZh,
    description_ru: descRu,
    description: descZh || descriptionRaw,
    tags_zh: tagsZh,
    tags_ru: tagsRu,
    tags: tagsZh,
    attributes_raw: attributes,
    specs_raw: attributes,
    detail_points_raw: detailPoints,
    meta_description_raw: metaDescription,
    images_all: imagesAll.map((url) => ({ url })),
    images_selected: (imagesSelected.length ? imagesSelected : imagesAll).map((url) => ({ url })),
    images: (imagesSelected.length ? imagesSelected : imagesAll),
    primary_image: primaryImage,
    collected_1688: collected1688,
    raw_1688: collected1688
  };
}

async function submitDraft() {
  try {
    const tab = await getActiveTab();
    if (!tab?.id || !tab.url?.includes("1688.com")) {
      setStatus("请先打开 1688 商品详情页", "error");
      return;
    }

    setStatus("正在提取当前1688页面原始数据...");
    const extracted = await sendToTab(tab.id, { type: "extractProductData" });
    if (!extracted?.ok) throw new Error(extracted?.error || "提取失败");

    latestRawData = extracted.payload;
    renderImages(extracted.payload.imageUrls || []);
    fillGenerated({
      title_zh: extracted.payload.title || "",
      tags_zh: [],
      description_zh: (extracted.payload.detailPoints || []).join("\n"),
      title_ru: "",
      tags_ru: [],
      description_ru: ""
    });

    const payload = buildDraftPayload(extracted.payload);
    setStatus("正在存入草稿箱...");
    const result = await sendToBackground({ type: "submitDraft", payload });
    if (!result?.ok) throw new Error(result?.error || "提交失败");
    setStatus("已存入草稿箱（1688原始数据）", "success");
  } catch (error) {
    setStatus(`错误: ${error.message || String(error)}`, "error");
  }
}
async function run() {
  try {
    setStatus("正在抓取 1688 页面和图片...");
    const tab = await getActiveTab();
    if (!tab?.id || !tab.url?.includes("1688.com")) {
      setStatus("请先打开 1688 商品详情页", "error");
      return;
    }

    const extracted = await sendToTab(tab.id, { type: "extractProductData" });
    if (!extracted?.ok) throw new Error(extracted?.error || "抓取失败");

    latestRawData = extracted.payload;
    setStatus("正在生成翻译文案...");

    const generated = await sendToBackground({
      type: "generateOzonRussian",
      payload: extracted.payload
    });
    if (!generated?.ok) throw new Error(generated?.error || "生成失败");

    fillGenerated(generated.payload);
    renderImages(extracted.payload.imageUrls || []);
    setStatus("生成完成，可编辑中文后重译", "success");
  } catch (error) {
    setStatus(`错误: ${error.message || String(error)}`, "error");
  }
}

async function optimizeFromChinese() {
  try {
    const title_zh = el.titleZhOut.value.trim();
    const tags_zh = parseTagsInput(el.tagsZhOut.value);
    const description_zh = el.descZhOut.value.trim();
    if (!title_zh || !description_zh) {
      setStatus("请先填写中文标题和中文描述", "error");
      return;
    }

    setStatus("正在按中文重译...");
    const result = await sendToBackground({
      type: "optimizeFromChinese",
      payload: {
        rawData: latestRawData || {},
        title_zh,
        tags_zh,
        description_zh
      }
    });
    if (!result?.ok) throw new Error(result?.error || "重译失败");

    fillGenerated(result.payload);
    setStatus("重译完成", "success");
  } catch (error) {
    setStatus(`错误: ${error.message || String(error)}`, "error");
  }
}

async function saveSelectedImages() {
  try {
    const urls = getSelectedImageUrls();
    if (!urls.length) {
      setStatus("请先勾选至少一张图片", "error");
      return;
    }

    const result = await sendToBackground({
      type: "downloadImages",
      payload: {
        title: el.titleZhOut.value.trim() || latestRawData?.title || "product",
        urls
      }
    });
    if (!result?.ok) throw new Error(result?.error || "下载失败");
    setStatus(`已提交下载 ${result.payload.count} 张原图`, "success");
  } catch (error) {
    setStatus(`错误: ${error.message || String(error)}`, "error");
  }
}

function wrapText(ctx, text, maxWidth) {
  const words = String(text || "").split(/\s+/);
  const lines = [];
  let line = "";
  for (const word of words) {
    const test = line ? `${line} ${word}` : word;
    if (ctx.measureText(test).width <= maxWidth) {
      line = test;
    } else {
      if (line) lines.push(line);
      line = word;
    }
  }
  if (line) lines.push(line);
  return lines;
}

async function urlToImageBitmap(url) {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`读取图片失败: ${response.status}`);
  return createImageBitmap(await response.blob());
}

async function renderRussianImage(url, index) {
  const bitmap = await urlToImageBitmap(url);
  const canvas = document.createElement("canvas");
  const extraH = Math.max(120, Math.floor(bitmap.height * 0.18));
  canvas.width = bitmap.width;
  canvas.height = bitmap.height + extraH;

  const ctx = canvas.getContext("2d");
  ctx.drawImage(bitmap, 0, 0);
  ctx.fillStyle = "#ffffff";
  ctx.fillRect(0, bitmap.height, canvas.width, extraH);
  ctx.fillStyle = "#0f172a";
  ctx.font = `${Math.max(18, Math.floor(canvas.width * 0.028))}px Segoe UI, Arial`;

  const text = `${(el.titleRuOut.value || "").trim()}  ${(el.tagsRuOut.value || "").trim()}`.trim();
  const lines = wrapText(ctx, text, canvas.width - 24).slice(0, 3);
  let y = bitmap.height + 28;
  const lineHeight = Math.max(24, Math.floor(canvas.width * 0.035));

  for (const line of lines) {
    ctx.fillText(line, 12, y);
    y += lineHeight;
  }

  const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/jpeg", 0.92));
  const objectUrl = URL.createObjectURL(blob);
  await chrome.downloads.download({
    url: objectUrl,
    filename: `1688-images-ru/${(el.titleZhOut.value || "product").replace(/[\\/:*?"<>|]+/g, "_")}/${String(index + 1).padStart(2, "0")}_ru.jpg`,
    conflictAction: "uniquify",
    saveAs: false
  });
  setTimeout(() => URL.revokeObjectURL(objectUrl), 30000);
}

async function saveRussianImages() {
  try {
    const urls = getSelectedImageUrls();
    if (!urls.length) {
      setStatus("请先勾选至少一张图片", "error");
      return;
    }
    if (!el.titleRuOut.value.trim()) {
      setStatus("请先生成俄语文案后再导出俄文化图片", "error");
      return;
    }

    let ok = 0;
    for (let i = 0; i < urls.length; i += 1) {
      try {
        await renderRussianImage(urls[i], i);
        ok += 1;
      } catch {
        // ignore single image failure
      }
    }
    setStatus(`已生成并下载 ${ok}/${urls.length} 张俄文化图片`, ok ? "success" : "error");
  } catch (error) {
    setStatus(`错误: ${error.message || String(error)}`, "error");
  }
}

async function copyField(type) {
  const map = {
    titleZh: el.titleZhOut.value,
    titleRu: el.titleRuOut.value,
    tagsZh: el.tagsZhOut.value,
    tagsRu: el.tagsRuOut.value,
    descZh: el.descZhOut.value,
    descRu: el.descRuOut.value
  };
  const text = map[type] || "";
  if (!text) {
    setStatus("没有可复制内容", "error");
    return;
  }
  await navigator.clipboard.writeText(text);
  setStatus("已复制", "success");
}

async function manualPoll() {
  const result = await sendToBackground({ type: "manualPoll" });
  setStatus(result?.ok ? "已手动拉取一次后台指令" : `拉取失败: ${result?.error || "unknown error"}`, result?.ok ? "success" : "error");
}

async function collectCurrentPage() {
  try {
    const tab = await getActiveTab();
    if (!tab?.id || !tab.url?.includes("1688.com")) {
      setStatus("请先打开 1688 页面后再采集", "error");
      return;
    }
    const result = await sendToTab(tab.id, { type: "collectData" });
    if (!result?.ok) throw new Error(result?.error || "采集失败");
    setStatus("当前页面数据已上报到 MaomaoApp", "success");
  } catch (error) {
    setStatus(`采集失败: ${error.message || String(error)}`, "error");
  }
}

el.saveSettingsBtn.addEventListener("click", saveSettings);
el.resetDefaultsBtn.addEventListener("click", () => {
  applyDefaultSettings();
  setStatus("已恢复默认调用地址、密钥和模型", "success");
  probeModels({ silent: true }).catch(() => {
    // ignore
  });
});
el.apiBase.addEventListener("input", scheduleProbeModels);
el.apiKey.addEventListener("input", scheduleProbeModels);
el.modelSelect.addEventListener("change", () => {
  if (el.modelSelect.value && el.modelSelect.value !== "__manual__") {
    el.model.value = el.modelSelect.value;
  }
});
el.testConnBtn.addEventListener("click", testConnection);
el.loadDebugBtn.addEventListener("click", loadDebugDump);
el.chatSendBtn.addEventListener("click", chatTest);
el.pollBtn.addEventListener("click", manualPoll);
el.collectBtn.addEventListener("click", collectCurrentPage);
el.runBtn.addEventListener("click", run);
el.optimizeBtn.addEventListener("click", optimizeFromChinese);
el.submitDraftBtn.addEventListener("click", submitDraft);
el.saveBtn.addEventListener("click", saveSelectedImages);
el.saveRuImageBtn.addEventListener("click", saveRussianImages);
el.openWebuiBtn.addEventListener("click", () => {
  chrome.tabs.create({ url: "http://127.0.0.1:51888" });
});
el.selectAllBtn.addEventListener("click", () => {
  el.imageList.querySelectorAll("input[type='checkbox']").forEach((cb) => {
    cb.checked = true;
  });
});
el.clearBtn.addEventListener("click", () => {
  el.imageList.querySelectorAll("input[type='checkbox']").forEach((cb) => {
    cb.checked = false;
  });
});
document.querySelectorAll(".copy").forEach((btn) => {
  btn.addEventListener("click", () => copyField(btn.dataset.copy));
});

loadSettings();
