const APP_BASE_URL = "http://127.0.0.1:51888";
const COMMANDS_ENDPOINT = `${APP_BASE_URL}/api/commands/next`;
const REPORT_ENDPOINT = `${APP_BASE_URL}/api/report`;
const DRAFTS_ENDPOINT = `${APP_BASE_URL}/api/ozon/drafts`;

const DEFAULT_API_BASE = "https://timesniper.club/v1";
const DEFAULT_API_KEY = "sk-wn1otkHTMN03IBDte49KmSlRKzj6QLXLrT14sgM4Jdh8kXG5";
const DEFAULT_MODEL = "gpt-5.1-codex";
let LAST_DEBUG_IO = null;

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
  const raw = String(text || "").trim();
  if (!raw) throw new Error("Model response is not valid JSON");

  const tryParse = (v) => {
    try {
      return JSON.parse(v);
    } catch {
      return null;
    }
  };

  const direct = tryParse(raw);
  if (direct) return direct;

  const fenced = raw.match(/```(?:json)?\s*([\s\S]*?)\s*```/i)?.[1]?.trim() || "";
  if (fenced) {
    const parsed = tryParse(fenced);
    if (parsed) return parsed;
  }

  const start = raw.indexOf("{");
  const end = raw.lastIndexOf("}");
  if (start >= 0 && end > start) {
    const parsed = tryParse(raw.slice(start, end + 1));
    if (parsed) return parsed;
  }

  const lines = raw
    .split(/\r?\n/)
    .map((x) => x.trim())
    .filter(Boolean);

  const pickValue = (patterns) => {
    for (const line of lines) {
      for (const p of patterns) {
        if (p.test(line)) {
          return line.split(/[:：]/).slice(1).join(":").trim();
        }
      }
    }
    return "";
  };

  const pickList = (patterns) => {
    const v = pickValue(patterns);
    if (!v) return [];
    return v
      .split(/[，,、|/;；\n\t ]+/)
      .map((x) => x.trim())
      .filter(Boolean);
  };

  const fallback = {
    title_zh: pickValue([/^title_zh/i, /^中文标题/i, /^标题（?中文）?/i]) || "",
    tags_zh: pickList([/^tags_zh/i, /^中文标签/i, /^标签（?中文）?/i]),
    description_zh: pickValue([/^description_zh/i, /^中文描述/i, /^描述（?中文）?/i]) || "",
    title_ru: pickValue([/^title_ru/i, /^俄语标题/i, /^标题（?俄语）?/i]) || "",
    tags_ru: pickList([/^tags_ru/i, /^俄语标签/i, /^标签（?俄语）?/i]),
    description_ru: pickValue([/^description_ru/i, /^俄语描述/i, /^描述（?俄语）?/i]) || ""
  };

  if (Object.values(fallback).some((v) => (Array.isArray(v) ? v.length > 0 : Boolean(v)))) {
    return fallback;
  }

  throw new Error("Model response is not valid JSON");
}

function normalizeApiBase(apiBase) {
  const base = cleanLine(apiBase || DEFAULT_API_BASE).replace(/\/+$/, "");
  if (base.endsWith("/chat/completions")) return base;
  return `${base}/chat/completions`;
}

function normalizeResponsesEndpoint(apiBase) {
  const base = cleanLine(apiBase || DEFAULT_API_BASE).replace(/\/+$/, "");
  if (base.endsWith("/responses")) return base;
  if (base.endsWith("/chat/completions")) return `${base.slice(0, -"/chat/completions".length)}/responses`;
  if (base.endsWith("/v1")) return `${base}/responses`;
  return `${base}/responses`;
}

function normalizeModelsEndpoint(apiBase) {
  const base = cleanLine(apiBase || DEFAULT_API_BASE).replace(/\/+$/, "");
  if (base.endsWith("/chat/completions")) return `${base.slice(0, -"/chat/completions".length)}/models`;
  if (base.endsWith("/v1")) return `${base}/models`;
  return `${base}/models`;
}

function cleanErrorBodyText(text) {
  const raw = String(text || "").trim();
  if (!raw) return "";
  const noScript = raw.replace(/<script[\s\S]*?<\/script>/gi, " ");
  const noStyle = noScript.replace(/<style[\s\S]*?<\/style>/gi, " ");
  return noStyle.replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
}

function parseModelIds(data) {
  const result = new Set();
  if (Array.isArray(data?.data)) {
    for (const item of data.data) {
      if (typeof item?.id === "string" && item.id.trim()) result.add(item.id.trim());
    }
  }
  if (Array.isArray(data?.models)) {
    for (const item of data.models) {
      if (typeof item === "string" && item.trim()) result.add(item.trim());
      if (typeof item?.id === "string" && item.id.trim()) result.add(item.id.trim());
    }
  }
  return Array.from(result).sort((a, b) => a.localeCompare(b));
}

async function listAvailableModels({ apiBase, apiKey }) {
  const endpoint = normalizeModelsEndpoint(apiBase);
  const response = await fetch(endpoint, {
    method: "GET",
    headers: { Authorization: `Bearer ${cleanLine(apiKey)}` }
  });

  const raw = await response.text();
  let data = {};
  try {
    data = raw ? JSON.parse(raw) : {};
  } catch {
    data = {};
  }

  if (!response.ok || data?.error?.message) {
    const msg = data?.error?.message || cleanErrorBodyText(raw) || `HTTP ${response.status}`;
    throw new Error(`Model list request failed: ${response.status} ${msg}`);
  }

  const models = parseModelIds(data);
  if (!models.length) throw new Error("No available models returned by provider");
  return models;
}

function extractTextFromContentParts(content) {
  if (!Array.isArray(content)) return "";
  return content
    .map((part) => {
      if (typeof part === "string") return part;
      if (typeof part?.text === "string") return part.text;
      if (typeof part?.text?.value === "string") return part.text.value;
      if (typeof part?.content === "string") return part.content;
      if (typeof part?.output_text === "string") return part.output_text;
      if (typeof part?.value === "string") return part.value;
      if (typeof part?.arguments === "string") return part.arguments;
      if (typeof part?.function?.arguments === "string") return part.function.arguments;
      return "";
    })
    .join("")
    .trim();
}

function extractAssistantText(data) {
  const isOpaqueId = (text) => {
    const t = String(text || "").trim();
    if (!t) return true;
    if (/^(resp|msg|chatcmpl|cmpl|run|call|tool|thread|conv)_[a-zA-Z0-9]+$/.test(t)) return true;
    if (/^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(t)) return true;
    if (/^[a-zA-Z0-9_-]{28,}$/.test(t) && !/[{}[\]\s]/.test(t)) return true;
    return false;
  };

  const pickText = (value) => {
    const t = String(value || "").trim();
    if (!t) return "";
    if (isOpaqueId(t)) return "";
    if (!/[ \n\t{}[\]:，。；;,.!?！？]/.test(t) && t.length > 40) return "";
    return t;
  };

  function collectStringsDeep(value, bucket, depth = 0) {
    if (depth > 8 || bucket.length > 300) return;
    if (typeof value === "string") {
      const t = value.trim();
      if (t && !isOpaqueId(t)) bucket.push(t);
      return;
    }
    if (Array.isArray(value)) {
      for (const item of value) collectStringsDeep(item, bucket, depth + 1);
      return;
    }
    if (value && typeof value === "object") {
      for (const v of Object.values(value)) collectStringsDeep(v, bucket, depth + 1);
    }
  }

  const choice = data?.choices?.[0];
  const content = choice?.message?.content;
  if (typeof content === "string") {
    const picked = pickText(content);
    if (picked) return picked;
  }

  const parts = extractTextFromContentParts(content);
  if (parts) {
    const picked = pickText(parts);
    if (picked) return picked;
  }

  const toolCallArgs = Array.isArray(choice?.message?.tool_calls)
    ? choice.message.tool_calls
        .map((x) => x?.function?.arguments || x?.arguments || "")
        .filter(Boolean)
        .join("\n")
        .trim()
    : "";
  if (toolCallArgs) {
    const picked = pickText(toolCallArgs);
    if (picked) return picked;
  }

  if (typeof choice?.text === "string") {
    const picked = pickText(choice.text);
    if (picked) return picked;
  }
  if (typeof data?.output_text === "string") {
    const picked = pickText(data.output_text);
    if (picked) return picked;
  }
  if (typeof data?.text === "string") {
    const picked = pickText(data.text);
    if (picked) return picked;
  }
  if (typeof data?.response === "string") {
    const picked = pickText(data.response);
    if (picked) return picked;
  }

  // Explicit responses API extraction: output[].content[] with text/value fields.
  if (Array.isArray(data?.output)) {
    for (const out of data.output) {
      const contentArr = Array.isArray(out?.content) ? out.content : [];
      for (const part of contentArr) {
        const candidates = [
          part?.text,
          part?.text?.value,
          part?.value,
          part?.output_text,
          part?.content
        ];
        for (const c of candidates) {
          const picked = pickText(c);
          if (picked) return picked;
        }
      }
    }
  }

  const output = Array.isArray(data?.output)
    ? data.output
        .map((x) => {
          const direct = extractTextFromContentParts(x?.content);
          if (direct) return direct;
          const nested = [];
          collectStringsDeep(x, nested, 0);
          return nested.join("\n");
        })
        .join("\n")
        .trim()
    : "";
  if (output) {
    const picked = pickText(output);
    if (picked) return picked;
  }

  const allStrings = [];
  collectStringsDeep(data, allStrings, 0);
  const jsonLike = allStrings.find((t) => t.includes("{") && t.includes("}"));
  if (jsonLike) return jsonLike;
  if (allStrings.length) return allStrings.sort((a, b) => b.length - a.length)[0];

  return "";
}

function shouldPreferResponsesApi(model) {
  const m = String(model || "").toLowerCase();
  return m.includes("gpt-5") || m.includes("codex");
}

function buildFallbackModels(primaryModel) {
  const lower = String(primaryModel || "").toLowerCase();
  const candidates = [];

  if (lower.includes("gpt-5") || lower.includes("codex")) {
    candidates.push("gpt-4.1-mini", "gpt-4o-mini", "gpt-4.1", "gpt-4o");
  }

  return candidates.filter((m) => m.toLowerCase() !== lower);
}

function hasUsablePayload(obj) {
  if (!obj || typeof obj !== "object") return false;
  const target = Array.isArray(obj) ? obj[0] || {} : obj;

  const hasText =
    Boolean(cleanLine(target.title_zh)) ||
    Boolean(cleanLine(target.description_zh)) ||
    Boolean(cleanLine(target.title_ru)) ||
    Boolean(cleanLine(target.description_ru));
  const hasTags =
    (Array.isArray(target.tags_zh) && target.tags_zh.length > 0) ||
    (Array.isArray(target.tags_ru) && target.tags_ru.length > 0);

  return hasText || hasTags;
}

async function postJsonWithRetry(url, body, headers, maxTries = 3) {
  const isRetryable = (status) => status === 429 || (status >= 500 && status <= 599);

  for (let i = 1; i <= maxTries; i += 1) {
    LAST_DEBUG_IO = {
      ts: new Date().toISOString(),
      attempt: i,
      endpoint: url,
      request: {
        headers,
        body
      },
      response: null
    };

    const response = await fetch(url, { method: "POST", headers, body: JSON.stringify(body) });
    const raw = await response.text();
    LAST_DEBUG_IO.response = {
      status: response.status,
      statusText: response.statusText,
      headers: Object.fromEntries(response.headers.entries()),
      body_raw: raw
    };

    let data = null;
    try {
      data = raw ? JSON.parse(raw) : {};
    } catch {
      data = null;
    }

    if (response.ok && data && !data.error) {
      return data;
    }

    const msg = data?.error?.message || cleanErrorBodyText(raw) || `HTTP ${response.status}`;
    if (!isRetryable(response.status) || i === maxTries) {
      throw new Error(`LLM API error: ${response.status} ${msg}`);
    }

    await new Promise((resolve) => setTimeout(resolve, i * 500));
  }

  throw new Error("LLM request failed after retries");
}

async function callResponsesApi({ apiBase, apiKey, model, messages }) {
  const endpoint = normalizeResponsesEndpoint(apiBase);
  let data = null;
  try {
    data = await postJsonWithRetry(
      endpoint,
      {
        model,
        input: (messages || []).map((m) => ({
          role: m.role === "system" ? "system" : "user",
          content: [{ type: "input_text", text: String(m.content || "") }]
        })),
        reasoning: { effort: "medium" },
        text: { format: { type: "json_object" } },
        store: false
      },
      {
        "Content-Type": "application/json",
        Authorization: `Bearer ${apiKey}`
      }
    );
  } catch {
    data = await postJsonWithRetry(
      endpoint,
      {
        model,
        input: (messages || []).map((m) => ({
          role: m.role === "system" ? "system" : "user",
          content: [{ type: "input_text", text: String(m.content || "") }]
        })),
        reasoning: { effort: "medium" },
        store: false
      },
      {
        "Content-Type": "application/json",
        Authorization: `Bearer ${apiKey}`
      }
    );
  }

  const content = extractAssistantText(data);
  if (!content) throw new Error("Responses API returned no extractable content");

  // Some gateway layers return completed status with empty output but only metadata IDs.
  // Treat this as invalid content and let upper layer fall back to chat/completions.
  const hasExplicitText =
    (typeof data?.output_text === "string" && data.output_text.trim()) ||
    (typeof data?.text === "string" && data.text.trim());
  if (Array.isArray(data?.output) && data.output.length === 0 && !hasExplicitText) {
    throw new Error("Responses API returned empty output array");
  }
  const parsed = safeJsonParse(content);
  if (!hasUsablePayload(parsed)) {
    throw new Error(`Responses API returned unusable payload (model=${model})`);
  }
  return parsed;
}

async function callChatCompletionsApi({ apiBase, apiKey, model, messages }) {
  const endpoint = normalizeApiBase(apiBase);

  let data = null;
  try {
    data = await postJsonWithRetry(
      endpoint,
      { model, temperature: 0.35, messages, response_format: { type: "json_object" } },
      { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` }
    );
  } catch {
    data = await postJsonWithRetry(
      endpoint,
      { model, temperature: 0.35, messages },
      { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` }
    );
  }

  const content = extractAssistantText(data);
  if (!content) {
    const finishReason = data?.choices?.[0]?.finish_reason || "unknown";
    throw new Error(`LLM response missing content (finish_reason=${finishReason}, model=${model})`);
  }
  const parsed = safeJsonParse(content);
  if (!hasUsablePayload(parsed)) {
    throw new Error(`Chat completions returned unusable payload (model=${model})`);
  }
  return parsed;
}

async function callModelApi({ apiBase, apiKey, model, messages }) {
  const tried = new Set();
  const queue = [];
  const pushModel = (m) => {
    const name = cleanLine(m);
    if (!name || tried.has(name)) return;
    queue.push(name);
    tried.add(name);
  };

  pushModel(model);
  buildFallbackModels(model).forEach(pushModel);

  // Dynamically extend fallback pool from provider model list.
  try {
    const discovered = await listAvailableModels({ apiBase, apiKey });
    const preferred = discovered.filter((m) => /gpt-4\.1-mini|gpt-4o-mini|gpt-4\.1|gpt-4o|gpt-5/i.test(m));
    const rest = discovered.filter((m) => !preferred.includes(m));
    [...preferred, ...rest].forEach(pushModel);
  } catch {
    // ignore model list failures and keep static fallback queue
  }

  let lastError = null;
  for (const candidate of queue.slice(0, 6)) {
    try {
      if (shouldPreferResponsesApi(candidate)) {
        try {
          return await callResponsesApi({ apiBase, apiKey, model: candidate, messages });
        } catch {
          return await callChatCompletionsApi({ apiBase, apiKey, model: candidate, messages });
        }
      }
      return await callChatCompletionsApi({ apiBase, apiKey, model: candidate, messages });
    } catch (err) {
      lastError = err;
      LAST_DEBUG_IO = {
        ...(LAST_DEBUG_IO || {}),
        fallback_note: `candidate_failed:${candidate}`,
        last_error: String(err?.message || err)
      };
    }
  }

  if (lastError) throw lastError;
  throw new Error(`LLM request failed for model ${model}`);
}

async function testModelConnection({ apiBase, apiKey, model }) {
  const chosenModel = cleanLine(model);
  if (!chosenModel) throw new Error("Model is required for connection test");

  if (shouldPreferResponsesApi(chosenModel)) {
    const endpoint = normalizeResponsesEndpoint(apiBase);
    const data = await postJsonWithRetry(
      endpoint,
      {
        model: chosenModel,
        input: [{ role: "user", content: [{ type: "input_text", text: "Reply with short ping." }] }],
        reasoning: { effort: "medium" },
        store: false,
        max_output_tokens: 32
      },
      { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` }
    );

    return {
      wire_api: "responses",
      model: chosenModel,
      preview: extractAssistantText(data).slice(0, 120) || "(empty)"
    };
  }

  const endpoint = normalizeApiBase(apiBase);
  const data = await postJsonWithRetry(
    endpoint,
    { model: chosenModel, messages: [{ role: "user", content: "Reply with short ping." }], temperature: 0, max_tokens: 32 },
    { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` }
  );

  return {
    wire_api: "chat_completions",
    model: chosenModel,
    preview: extractAssistantText(data).slice(0, 120) || "(empty)"
  };
}

function buildChineseMessages({ draft, rawData, userEdited }) {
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
        "You are a Chinese-speaking e-commerce copywriter for Ozon listings.",
        "任务：基于 1688 商品原始信息（title/attributes/detailPoints）和可编辑草稿 draft 生成高质量中文标题、标签和描述。",
        "要求：",
        "1) title_zh 不超过 60 个字符，突出核心卖点，不写价格、库存、MOQ、发货速度等。",
        "2) tags_zh 是 8-12 个中文关键词数组，去除库存/数量/价格含义词，可人工再编辑。",
        "3) description_zh 为 2-3 段中文文案，概述产品卖点与应用场景，可直接复制编辑。",
        "4) 当 userEdited 为 true 时，draft 内内容优先，AI 仅做润色补充。",
        "输出：仅返回 JSON，对象字段必须只有 title_zh, tags_zh, description_zh，且 tags_zh 为字符串数组。"
      ].join("\n")
    },
    { role: "user", content: JSON.stringify(payload) }
  ];
}

function normalizeChineseResult(result, fallbackDraft) {
  const normalizedResult = Array.isArray(result) ? result[0] || {} : result || {};
  const title_zh = stripHashPrefix(normalizedResult?.title_zh) || fallbackDraft.title_zh;
  const tags_zh = normalizeTags(
    Array.isArray(normalizedResult?.tags_zh) && normalizedResult.tags_zh.length
      ? normalizedResult.tags_zh.map(cleanLine)
      : fallbackDraft.tags_zh
  );
  const description_zh = stripHashPrefix(normalizedResult?.description_zh) || fallbackDraft.description_zh;
  return { title_zh, tags_zh, description_zh };
}

function buildRussianMessages(chinesePayload) {
  const payload = {
    title_zh: chinesePayload?.title_zh || "",
    tags_zh: Array.isArray(chinesePayload?.tags_zh) ? chinesePayload.tags_zh : [],
    description_zh: chinesePayload?.description_zh || ""
  };

  return [
    {
      role: "system",
      content: [
        "You are a bilingual translator for cross-border e-commerce listings.",
        "Translate the provided Chinese title, tags, and description into Russian while keeping the exact product meaning.",
        "Rules:",
        "1) title_ru 和 description_ru 要自然流畅，保持营销语气，但不得添加不存在的规格或促销。",
        "2) tags_ru 输出 8-12 个俄语标签字符串，必须是 Ozon 风格并带 # 前缀，可用意译或音译，但语义需与中文标签一致。",
        "3) 仅返回 JSON，包含 title_ru, tags_ru(array), description_ru 三个字段，不包含中文。"
      ].join("\n")
    },
    { role: "user", content: JSON.stringify(payload) }
  ];
}

function normalizeRussianResult(result, chinesePayload) {
  const normalizedResult = Array.isArray(result) ? result[0] || {} : result || {};
  const title_ru = stripHashPrefix(normalizedResult?.title_ru) || stripHashPrefix(chinesePayload?.title_zh) || "Товар";

  const sourceTags = Array.isArray(normalizedResult?.tags_ru) && normalizedResult.tags_ru.length
    ? normalizedResult.tags_ru
    : Array.isArray(chinesePayload?.tags_zh)
      ? chinesePayload.tags_zh
      : [];

  const tags_ru = dedupe(
    sourceTags
      .map((t) => toOzonTag(t))
      .filter(Boolean)
      .filter((t) => !hasStockMeaning(t)),
    12
  );

  const description_ru =
    stripHashPrefix(normalizedResult?.description_ru) ||
    stripHashPrefix(chinesePayload?.description_zh) ||
    "Описание товара отсутствует.";

  return { title_ru, tags_ru, description_ru };
}

async function callModelText({ apiBase, apiKey, model, text }) {
  const chosenModel = cleanLine(model) || DEFAULT_MODEL;
  const inputText = String(text || "").trim();
  if (!inputText) throw new Error("Empty input");

  const tryResponses = async (m) => {
    const endpoint = normalizeResponsesEndpoint(apiBase);
    const data = await postJsonWithRetry(
      endpoint,
      {
        model: m,
        input: [{ role: "user", content: [{ type: "input_text", text: inputText }] }],
        reasoning: { effort: "medium" },
        store: false
      },
      { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` }
    );
    const content = extractAssistantText(data);
    if (!content) throw new Error("Empty responses content");
    if (Array.isArray(data?.output) && data.output.length === 0 && !data?.output_text) {
      throw new Error("Responses output empty");
    }
    return content;
  };

  const tryChat = async (m) => {
    const endpoint = normalizeApiBase(apiBase);
    const data = await postJsonWithRetry(
      endpoint,
      { model: m, messages: [{ role: "user", content: inputText }], temperature: 0.2 },
      { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` }
    );
    const content = extractAssistantText(data);
    if (!content) throw new Error("Empty chat content");
    return content;
  };

  // Primary attempt
  try {
    if (shouldPreferResponsesApi(chosenModel)) return await tryResponses(chosenModel);
    return await tryChat(chosenModel);
  } catch (_err) {
    // fallback below
  }

  // Secondary: try opposite wire with same model
  try {
    if (shouldPreferResponsesApi(chosenModel)) return await tryChat(chosenModel);
    return await tryResponses(chosenModel);
  } catch (_err) {
    // fallback below
  }

  // Final: try a small set of common models to validate connectivity
  const fallbacks = buildFallbackModels(chosenModel);
  for (const fb of fallbacks.slice(0, 3)) {
    try {
      if (shouldPreferResponsesApi(fb)) return await tryResponses(fb);
      return await tryChat(fb);
    } catch (_err) {
      // keep trying
    }
  }

  throw new Error("Chat test failed for all attempted models");
}

function getSettings() {
  return new Promise((resolve) => {
    chrome.storage.sync.get(["apiBase", "apiKey", "model"], (stored) => {
      resolve({
        apiBase: stored.apiBase || DEFAULT_API_BASE,
        apiKey: stored.apiKey || DEFAULT_API_KEY,
        model: stored.model || DEFAULT_MODEL
      });
    });
  });
}

async function generateOrOptimize({ rawData, draftOverride, userEdited }) {
  const settings = await getSettings();
  const fallbackDraft = {
    ...buildDraft(rawData || {}),
    ...(draftOverride || {})
  };
  fallbackDraft.tags_zh = normalizeTags(fallbackDraft.tags_zh);

  const chineseResultRaw = await callModelApi({
    apiBase: settings.apiBase,
    apiKey: settings.apiKey,
    model: settings.model,
    messages: buildChineseMessages({ draft: fallbackDraft, rawData, userEdited })
  });

  const chineseResult = normalizeChineseResult(chineseResultRaw, fallbackDraft);

  const russianResultRaw = await callModelApi({
    apiBase: settings.apiBase,
    apiKey: settings.apiKey,
    model: settings.model,
    messages: buildRussianMessages(chineseResult)
  });

  const russianResult = normalizeRussianResult(russianResultRaw, chineseResult);

  return { ...chineseResult, ...russianResult, engine: "llm" };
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

async function fetchNextCommand() {
  try {
    const res = await fetch(COMMANDS_ENDPOINT, { method: "GET" });
    if (!res.ok) return null;
    const data = await res.json();
    return data?.type ? data : null;
  } catch {
    return null;
  }
}

async function reportResult(payload) {
  try {
    await fetch(REPORT_ENDPOINT, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
  } catch {
    // ignore
  }
}

async function ensureTab(url) {
  const tabs = await chrome.tabs.query({});
  const existing = tabs.find((tab) => tab.url && tab.url.startsWith(url));
  if (existing?.id) {
    await chrome.tabs.update(existing.id, { active: true });
    return existing.id;
  }
  const created = await chrome.tabs.create({ url });
  return created.id;
}

async function getActiveTabId() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  return tab?.id;
}

async function executeCommand(cmd) {
  if (cmd.type === "navigate") {
    const targetUrl = cmd.payload?.url;
    if (!targetUrl) return;
    await ensureTab(targetUrl);
    await reportResult({ id: cmd.id, ok: true });
    return;
  }

  if (cmd.type === "add1688Cart") {
    const targetUrl = cmd.payload?.url;
    const tabId = targetUrl ? await ensureTab(targetUrl) : await getActiveTabId();
    if (!tabId) return;
    await chrome.tabs.sendMessage(tabId, { type: "addToCart", payload: cmd.payload });
    await reportResult({ id: cmd.id, ok: true });
    return;
  }

  if (cmd.type === "collectPage") {
    const tabId = await getActiveTabId();
    if (!tabId) return;
    await chrome.tabs.sendMessage(tabId, { type: "collectData" });
    await reportResult({ id: cmd.id, ok: true });
  }
}

async function pollOnce() {
  const cmd = await fetchNextCommand();
  if (cmd) await executeCommand(cmd);
}

function seedDefaultSettings() {
  chrome.storage.sync.get(["apiBase", "apiKey", "model"], (stored) => {
    chrome.storage.sync.set({
      apiBase: stored.apiBase || DEFAULT_API_BASE,
      apiKey: stored.apiKey || DEFAULT_API_KEY,
      model: stored.model || DEFAULT_MODEL
    });
  });
}

chrome.runtime.onInstalled.addListener(() => {
  seedDefaultSettings();
  chrome.alarms.create("maomao_poll", { periodInMinutes: 1 });
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true });
});

chrome.runtime.onStartup.addListener(() => {
  chrome.alarms.create("maomao_poll", { periodInMinutes: 1 });
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true });
});

chrome.action.onClicked.addListener(async (tab) => {
  if (!tab?.id) return;
  await chrome.sidePanel.open({ tabId: tab.id });
});

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === "maomao_poll") {
    pollOnce();
  }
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
        apiKey: cleanLine(message.payload?.apiKey) || DEFAULT_API_KEY,
        model: cleanLine(message.payload?.model) || DEFAULT_MODEL
      },
      () => sendResponse({ ok: true })
    );
    return true;
  }

  if (message?.type === "listModels") {
    listAvailableModels({
      apiBase: message.payload?.apiBase || DEFAULT_API_BASE,
      apiKey: message.payload?.apiKey || DEFAULT_API_KEY
    })
      .then((models) => sendResponse({ ok: true, payload: { models } }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "testConnection") {
    testModelConnection({
      apiBase: message.payload?.apiBase || DEFAULT_API_BASE,
      apiKey: message.payload?.apiKey || DEFAULT_API_KEY,
      model: message.payload?.model || DEFAULT_MODEL
    })
      .then((payload) => sendResponse({ ok: true, payload }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "getLastDebugIO") {
    sendResponse({ ok: true, payload: LAST_DEBUG_IO });
    return true;
  }

  if (message?.type === "generateOzonRussian") {
    generateOrOptimize({ rawData: message.payload, userEdited: false })
      .then((payload) => sendResponse({ ok: true, payload }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "optimizeFromChinese") {
    generateOrOptimize({
      rawData: message.payload?.rawData || {},
      draftOverride: {
        title_zh: stripHashPrefix(message.payload?.title_zh),
        tags_zh: normalizeTags(message.payload?.tags_zh || []),
        description_zh: stripHashPrefix(message.payload?.description_zh)
      },
      userEdited: true
    })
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

  if (message?.type === "manualPoll") {
    pollOnce()
      .then(() => sendResponse({ ok: true }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "reportData") {
    reportResult({ source: "content", payload: message.payload })
      .then(() => sendResponse({ ok: true }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  if (message?.type === "submitDraft") {
    fetch(DRAFTS_ENDPOINT, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ source: "plugin", payload: message.payload })
    })
      .then(async (res) => {
        if (!res.ok) {
          const text = await res.text().catch(() => "");
          throw new Error(`Bridge HTTP ${res.status} ${res.statusText}${text ? ` | ${text}` : ""}`);
        }
        return sendResponse({ ok: true });
      })
      .catch((error) => {
        const msg = String(error?.message || error || "Unknown bridge error");
        const hint = msg.includes("Failed to fetch")
          ? "Failed to fetch（请确认 MaomaoApp 已运行，且桥接地址为 http://127.0.0.1:51888）"
          : msg;
        sendResponse({ ok: false, error: hint });
      });
    return true;
  }

  if (message?.type === "chatTest") {
    callModelText({
      apiBase: message.payload?.apiBase || DEFAULT_API_BASE,
      apiKey: message.payload?.apiKey || DEFAULT_API_KEY,
      model: message.payload?.model || DEFAULT_MODEL,
      text: message.payload?.text || ""
    })
      .then((text) => sendResponse({ ok: true, payload: { text } }))
      .catch((error) => sendResponse({ ok: false, error: String(error.message || error) }));
    return true;
  }

  return false;
});
