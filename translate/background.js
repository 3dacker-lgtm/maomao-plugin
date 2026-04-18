const GOOGLE_TRANSLATE_URL = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=ru&dt=t&q=";
const DEFAULT_API_BASE = "https://api.groq.com/openai/v1/chat/completions";
const DEFAULT_MODEL = "llama-3.1-8b-instant";

const STOCK_WORD_RE = /(库存|起订|起批|混批|件起批|发货|销量|月销|成交|拍下|库存量|可售|min\s*order|moq|pcs|piece|数量|件|个)$/i;

function dedupe(items, maxCount = 20) {
  const seen = new Set();
  for (const item of items || []) {
    const value = String(item || "").replace(/\s+/g, " ").trim();
    if (!value || seen.has(value)) continue;
    seen.add(value);
    if (seen.size >= maxCount) break;
  }
  return Array.from(seen);
}

function cleanLine(text) {
  return String(text || "").replace(/\s+/g, " ").trim();
}

function stripHashPrefix(text) {
  return cleanLine(text).replace(/#/g, "").trim();
}

function hasStockMeaning(text) {
  const t = cleanLine(text);
  if (!t) return true;
  if (STOCK_WORD_RE.test(t)) return true;
  if (/^\d+[\d\s.,-]*$/.test(t)) return true;
  if (/(¥|￥|\$|usd|rmb|元)/i.test(t)) return true;
  if (/\d+\s*(件|个|pcs|piece|箱|包|套)/i.test(t)) return true;
  return false;
}

function splitKeywords(text) {
  return String(text || "")
    .split(/[，,、|/;；\n\t]/)
    .map((s) => cleanLine(s))
    .filter((s) => s.length >= 2 && s.length <= 40)
    .filter((s) => !hasStockMeaning(s));
}

function toOzonTag(text) {
  const base = cleanLine(text)
    .replace(/["'`]+/g, "")
    .replace(/[(){}\[\]<>]+/g, " ")
    .replace(/[\u3000\s]+/g, "_")
    .replace(/[.,;:!?，。；：！？]+/g, "")
    .replace(/_+/g, "_")
    .replace(/^_+|_+$/g, "");
  if (!base) return "";
  return base.startsWith("#") ? base : `#${base}`;
}

function normalizeTags(tags) {
  return dedupe((Array.isArray(tags) ? tags : []).map(stripHashPrefix), 16).filter((t) => !hasStockMeaning(t));
}

function buildDraft(rawData) {
  const title = stripHashPrefix(rawData?.title || "商品");
  const attrs = dedupe((rawData?.attributes || []).map(cleanLine), 30).filter((x) => !hasStockMeaning(x));
  const points = dedupe((rawData?.detailPoints || []).map(cleanLine), 40).filter((x) => !hasStockMeaning(x));

  const tagSeed = dedupe(
    [
      ...splitKeywords(title),
      ...attrs.flatMap((s) => splitKeywords(s)),
      ...points.flatMap((s) => splitKeywords(s))
    ],
    12
  );

  const usageText = points.slice(0, 8).join("；");
  const featureText = attrs.slice(0, 8).join("；");
  const zhDescription = [
    `产品概述：${title}。`,
    featureText ? `核心参数与特点：${featureText}。` : "核心参数与特点：以商品详情页参数为准。",
    usageText ? `适用场景与卖点：${usageText}。` : "适用场景与卖点：适合日常使用与礼品场景。"
  ].join("\n\n");

  return {
    title_zh: title,
    tags_zh: tagSeed,
    description_zh: zhDescription
  };
}

function safeJsonParse(text) {
  try {
    return JSON.parse(text);
  } catch {
    const start = String(text || "").indexOf("{");
    const end = String(text || "").lastIndexOf("}");
    if (start >= 0 && end > start) {
      return JSON.parse(String(text).slice(start, end + 1));
    }
    throw new Error("Model response is not valid JSON");
  }
}

async function translateTextToRu(text) {
  const query = encodeURIComponent(String(text || ""));
  const response = await fetch(`${GOOGLE_TRANSLATE_URL}${query}`);
  if (!response.ok) {
    const errText = await response.text();
    throw new Error(`Google Translate error: ${response.status} ${errText}`);
  }

  const data = await response.json();
  const lines = data?.[0];
  if (!Array.isArray(lines)) return "";
  return lines.map((part) => (Array.isArray(part) ? part[0] : "")).join("").trim();
}

async function translateByGoogle(draft) {
  const [title_ru, description_ru] = await Promise.all([
    translateTextToRu(draft.title_zh),
    translateTextToRu(draft.description_zh)
  ]);

  const tagsRuRaw = [];
  for (const tag of draft.tags_zh.slice(0, 12)) {
    const ru = await translateTextToRu(tag);
    if (!ru || hasStockMeaning(ru)) continue;
    tagsRuRaw.push(toOzonTag(ru));
  }

  return {
    title_zh: draft.title_zh,
    tags_zh: draft.tags_zh,
    description_zh: draft.description_zh,
    title_ru: title_ru || "Товар",
    tags_ru: dedupe(tagsRuRaw.filter(Boolean), 12),
    description_ru: description_ru || "Описание товара отсутствует.",
    engine: "google-free"
  };
}

function hasUsableLlmSettings(settings) {
  return Boolean(cleanLine(settings?.apiKey) && cleanLine(settings?.apiBase) && cleanLine(settings?.model));
}

async function callOpenAICompat({ apiBase, apiKey, model, messages }) {
  const endpoint = cleanLine(apiBase) || DEFAULT_API_BASE;
  const bodyBase = {
    model,
    temperature: 0.35,
    messages
  };

  const headers = {
    "Content-Type": "application/json",
    Authorization: `Bearer ${apiKey}`
  };

  let response = await fetch(endpoint, {
    method: "POST",
    headers,
    body: JSON.stringify({ ...bodyBase, response_format: { type: "json_object" } })
  });

  if (!response.ok) {
    response = await fetch(endpoint, {
      method: "POST",
      headers,
      body: JSON.stringify(bodyBase)
    });
  }

  if (!response.ok) {
    const errText = await response.text();
    throw new Error(`LLM API error: ${response.status} ${errText}`);
  }

  const data = await response.json();
  const content = data?.choices?.[0]?.message?.content;
  if (!content) throw new Error("LLM response missing content");
  return safeJsonParse(content);
}

function buildLlmMessages({ draft, rawData, userEdited }) {
  const payload = {
    draft,
    rawData: {
      title: rawData?.title || "",
      price: rawData?.price || "",
      attributes: rawData?.attributes || [],
      detailPoints: rawData?.detailPoints || []
    },
    userEdited: Boolean(userEdited)
  };

  return [
    {
      role: "system",
      content: [
        "You are an Ozon e-commerce copywriter and translator.",
        "Task: optimize Chinese listing copy then produce Russian listing copy.",
        "Rules:",
        "1) Preserve factual product meaning. Do not invent specs.",
        "2) Remove stock/quantity/MOQ/price/sales info from tags.",
        "3) Russian tags must be Ozon style and start with #.",
        "4) Keep Chinese concise and editable style.",
        "5) Return strict JSON only with fields:",
        "title_zh, tags_zh(string array), description_zh, title_ru, tags_ru(string array), description_ru"
      ].join("\n")
    },
    {
      role: "user",
      content: JSON.stringify(payload)
    }
  ];
}

function normalizeLlmResult(result, fallbackDraft) {
  const title_zh = stripHashPrefix(result?.title_zh) || fallbackDraft.title_zh;
  const tags_zh = normalizeTags(result?.tags_zh?.map?.(cleanLine) || fallbackDraft.tags_zh);
  const description_zh = stripHashPrefix(result?.description_zh) || fallbackDraft.description_zh;

  const title_ru = stripHashPrefix(result?.title_ru) || "Товар";
  const tags_ru = dedupe(
    (Array.isArray(result?.tags_ru) ? result.tags_ru : [])
      .map((t) => toOzonTag(t))
      .filter(Boolean)
      .filter((t) => !hasStockMeaning(t)),
    12
  );
  const description_ru = stripHashPrefix(result?.description_ru) || "Описание товара отсутствует.";

  return { title_zh, tags_zh, description_zh, title_ru, tags_ru, description_ru, engine: "llm" };
}

async function generateOrOptimize({ rawData, draftOverride, settings, userEdited }) {
  const fallbackDraft = {
    ...buildDraft(rawData || {}),
    ...(draftOverride || {})
  };
  fallbackDraft.tags_zh = normalizeTags(fallbackDraft.tags_zh);

  if (!hasUsableLlmSettings(settings)) {
    return translateByGoogle(fallbackDraft);
  }

  try {
    const llmResult = await callOpenAICompat({
      apiBase: settings.apiBase,
      apiKey: settings.apiKey,
      model: settings.model,
      messages: buildLlmMessages({ draft: fallbackDraft, rawData, userEdited })
    });
    return normalizeLlmResult(llmResult, fallbackDraft);
  } catch (_err) {
    return translateByGoogle(fallbackDraft);
  }
}

function sanitizeFilenamePart(value, fallback = "product") {
  const cleaned = String(value || "")
    .replace(/[\\/:*?"<>|]+/g, "_")
    .replace(/\s+/g, " ")
    .trim();
  return cleaned || fallback;
}

function guessExt(url) {
  const m = String(url).match(/\.([a-zA-Z0-9]{3,4})(?:\?|$)/);
  return m ? m[1].toLowerCase() : "jpg";
}

async function downloadImages(payload) {
  const title = sanitizeFilenamePart(payload?.title || "product");
  const urls = Array.isArray(payload?.urls) ? payload.urls : [];
  let count = 0;

  for (let i = 0; i < urls.length; i += 1) {
    const url = urls[i];
    if (!/^https?:\/\//i.test(String(url || ""))) continue;
    const ext = guessExt(url);
    const filename = `1688-images/${title}/${String(i + 1).padStart(2, "0")}.${ext}`;
    await chrome.downloads.download({ url, filename, conflictAction: "uniquify", saveAs: false });
    count += 1;
  }

  return count;
}

function getSettings() {
  return new Promise((resolve) => {
    chrome.storage.sync.get(["apiBase", "apiKey", "model"], (stored) => {
      resolve({
        apiBase: stored.apiBase || DEFAULT_API_BASE,
        apiKey: stored.apiKey || "",
        model: stored.model || DEFAULT_MODEL
      });
    });
  });
}

chrome.runtime.onInstalled.addListener(() => {
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true });
});

chrome.runtime.onStartup.addListener(() => {
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true });
});

chrome.action.onClicked.addListener(async (tab) => {
  if (!tab?.id) return;
  await chrome.sidePanel.open({ tabId: tab.id });
});

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (message?.type === "getSettings") {
    getSettings().then((payload) => sendResponse({ ok: true, payload }));
    return true;
  }

  if (message?.type === "saveSettings") {
    chrome.storage.sync.set(
      {
        apiBase: cleanLine(message.payload?.apiBase) || DEFAULT_API_BASE,
        apiKey: cleanLine(message.payload?.apiKey) || "",
        model: cleanLine(message.payload?.model) || DEFAULT_MODEL
      },
      () => sendResponse({ ok: true })
    );
    return true;
  }

  if (message?.type === "generateOzonRussian") {
    getSettings()
      .then((settings) => generateOrOptimize({ rawData: message.payload, settings, userEdited: false }))
      .then((payload) => sendResponse({ ok: true, payload }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "optimizeFromChinese") {
    getSettings()
      .then((settings) =>
        generateOrOptimize({
          rawData: message.payload?.rawData || {},
          draftOverride: {
            title_zh: stripHashPrefix(message.payload?.title_zh),
            tags_zh: normalizeTags(message.payload?.tags_zh || []),
            description_zh: stripHashPrefix(message.payload?.description_zh)
          },
          settings,
          userEdited: true
        })
      )
      .then((payload) => sendResponse({ ok: true, payload }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "downloadImages") {
    downloadImages(message.payload)
      .then((count) => sendResponse({ ok: true, payload: { count } }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  return false;
});
const TEST_SENTINEL = true;
