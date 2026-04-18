const GROQ_BASE = "https://api.groq.com/openai/v1/chat/completions";

const el = {
  apiBase: document.getElementById("apiBase"),
  apiKey: document.getElementById("apiKey"),
  modelPreset: document.getElementById("modelPreset"),
  model: document.getElementById("model"),
  saveSettingsBtn: document.getElementById("saveSettingsBtn"),
  presetGroqBtn: document.getElementById("presetGroqBtn"),

  runBtn: document.getElementById("runBtn"),
  optimizeBtn: document.getElementById("optimizeBtn"),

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

  status: document.getElementById("status"),
  imageList: document.getElementById("imageList"),
  imgCount: document.getElementById("imgCount")
};

let latestRawData = null;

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

function fillGenerated(payload) {
  el.titleZhOut.value = payload.title_zh || "";
  el.titleRuOut.value = payload.title_ru || "";
  el.tagsZhOut.value = (payload.tags_zh || []).join(", ");
  el.tagsRuOut.value = (payload.tags_ru || []).join(" ");
  el.descZhOut.value = payload.description_zh || "";
  el.descRuOut.value = payload.description_ru || "";
}

function syncModelInputVisibility() {
  const preset = el.modelPreset.value;
  if (preset === "custom") {
    el.model.disabled = false;
    el.model.placeholder = "如 qwen/qwen3-32b 或其它可用模型";
  } else {
    el.model.disabled = true;
    el.model.value = preset;
  }
}

async function loadSettings() {
  const result = await sendToBackground({ type: "getSettings" });
  if (!result?.ok) return;
  el.apiBase.value = result.payload.apiBase || GROQ_BASE;
  el.apiKey.value = result.payload.apiKey || "";

  const model = result.payload.model || "";
  const presetExists = Array.from(el.modelPreset.options).some((opt) => opt.value === model);
  if (presetExists && model !== "custom") {
    el.modelPreset.value = model;
    el.model.value = model;
  } else {
    el.modelPreset.value = "custom";
    el.model.value = model;
  }
  syncModelInputVisibility();
}

async function saveSettings() {
  const model = el.modelPreset.value === "custom" ? el.model.value.trim() : el.modelPreset.value;
  const result = await sendToBackground({
    type: "saveSettings",
    payload: {
      apiBase: el.apiBase.value.trim(),
      apiKey: el.apiKey.value.trim(),
      model
    }
  });

  if (result?.ok) {
    setStatus("API与模型设置已保存", "success");
  } else {
    setStatus("保存设置失败", "error");
  }
}

async function run() {
  try {
    setStatus("正在抓取页面信息（含>=500x500图片）...");
    const tab = await getActiveTab();
    if (!tab?.id || !tab.url?.includes("1688.com")) {
      setStatus("请先打开 1688 商品详情页", "error");
      return;
    }

    const extracted = await sendToTab(tab.id, { type: "extractProductData" });
    if (!extracted?.ok) throw new Error(extracted?.error || "抓取失败");

    latestRawData = extracted.payload;

    setStatus("正在生成文案（优先走你配置的模型API）...");
    const generated = await sendToBackground({ type: "generateOzonRussian", payload: extracted.payload });

    if (!generated?.ok) throw new Error(generated?.error || "生成失败");

    fillGenerated(generated.payload);
    renderImages(extracted.payload.imageUrls || []);
    setStatus("生成完成：直接在下方改中文，再点右下“按中文优化重译”", "success");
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

    setStatus("正在根据你编辑的中文进行优化与重译...");
    const result = await sendToBackground({
      type: "optimizeFromChinese",
      payload: {
        rawData: latestRawData || {},
        title_zh,
        tags_zh,
        description_zh
      }
    });

    if (!result?.ok) throw new Error(result?.error || "优化失败");

    fillGenerated(result.payload);
    setStatus("优化完成：中文和俄语已同步更新", "success");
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

    setStatus("正在保存原图...");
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
  const blob = await response.blob();
  return createImageBitmap(blob);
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

  const title = (el.titleRuOut.value || "").trim();
  const tags = (el.tagsRuOut.value || "").trim();
  const text = `${title}${tags ? `  ${tags}` : ""}`;

  const lines = wrapText(ctx, text, canvas.width - 24).slice(0, 3);
  const lineHeight = Math.max(24, Math.floor(canvas.width * 0.035));
  let y = bitmap.height + 28;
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

    setStatus("正在生成俄文化图片...");
    let ok = 0;
    for (let i = 0; i < urls.length; i += 1) {
      try {
        await renderRussianImage(urls[i], i);
        ok += 1;
      } catch (_e) {
        // skip failed image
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

el.runBtn.addEventListener("click", run);
el.optimizeBtn.addEventListener("click", optimizeFromChinese);
el.saveBtn.addEventListener("click", saveSelectedImages);
el.saveRuImageBtn.addEventListener("click", saveRussianImages);
el.saveSettingsBtn.addEventListener("click", saveSettings);

el.modelPreset.addEventListener("change", syncModelInputVisibility);

el.presetGroqBtn.addEventListener("click", () => {
  el.apiBase.value = GROQ_BASE;
  el.modelPreset.value = "llama-3.1-8b-instant";
  syncModelInputVisibility();
  setStatus("已应用 Groq 预设，请填入 Key 后保存", "success");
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
