(function () {
  function cleanText(value) {
    return String(value || "").replace(/\s+/g, " ").trim();
  }

  function decodeUnicodeEscapes(text) {
    return String(text || "").replace(/\\u([0-9a-fA-F]{4})/g, (_m, hex) => {
      try {
        return String.fromCharCode(parseInt(hex, 16));
      } catch {
        return "";
      }
    });
  }

  function isLikelyShopText(text) {
    const t = cleanText(text);
    if (!t) return true;
    return /(有限公司|公司|店铺|旗舰店|专营店|专卖店|商行|工厂|店)$/i.test(t);
  }

  function isLikelyProductTitle(text) {
    const t = cleanText(text);
    if (!t) return false;
    if (t.length < 6 || t.length > 160) return false;
    if (isLikelyShopText(t)) return false;
    return true;
  }

  function normalizeTitle(text) {
    return cleanText(text)
      .replace(/\s*-\s*(阿里巴巴|1688).*/i, "")
      .replace(/^商品名称[:：]?/i, "")
      .trim();
  }

  function pickText(selectors) {
    for (const selector of selectors) {
      const node = document.querySelector(selector);
      const value = normalizeTitle(node?.textContent || "");
      if (isLikelyProductTitle(value)) return value;
    }
    return "";
  }

  function pickTexts(selectors, maxCount = 20) {
    const seen = new Set();
    for (const selector of selectors) {
      const nodes = document.querySelectorAll(selector);
      for (const node of nodes) {
        const txt = cleanText(node?.textContent || "");
        if (!txt || txt.length < 2 || seen.has(txt)) continue;
        seen.add(txt);
        if (seen.size >= maxCount) return Array.from(seen);
      }
    }
    return Array.from(seen);
  }

  function getScriptTexts() {
    const scripts = [];
    document.querySelectorAll("script").forEach((s) => {
      const txt = s.textContent || "";
      if (txt.length > 20) scripts.push(txt);
    });
    return scripts;
  }

  function extractTitleFromScripts(scriptTexts) {
    const candidates = [];

    const subjectRegex = /"subject"\s*:\s*"([^"\\]*(?:\\.[^"\\]*)*)"/g;
    for (const block of scriptTexts) {
      let m;
      while ((m = subjectRegex.exec(block)) !== null) {
        const value = normalizeTitle(decodeUnicodeEscapes(m[1]));
        if (isLikelyProductTitle(value)) candidates.push({ value, score: 100 });
      }
    }

    const titleRegex = /"(?:offerTitle|title|name)"\s*:\s*"([^"\\]*(?:\\.[^"\\]*)*)"/g;
    for (const block of scriptTexts) {
      let m;
      while ((m = titleRegex.exec(block)) !== null) {
        const value = normalizeTitle(decodeUnicodeEscapes(m[1]));
        if (!isLikelyProductTitle(value)) continue;
        const score = /项链|耳环|手链|服装|鞋|包|配件|家居|五金|玩具|电子|美妆/.test(value) ? 15 : 10;
        candidates.push({ value, score });
      }
    }

    candidates.sort((a, b) => b.score - a.score || b.value.length - a.value.length);
    return candidates[0]?.value || "";
  }

  function collectImageUrlsFromScripts(scriptTexts) {
    const urls = new Set();
    const imageUrlRegex = /https?:\\?\/\\?\/[^"'\s]+\.(?:jpg|jpeg|png|webp)(?:\?[^"'\s]*)?/gi;

    for (const script of scriptTexts) {
      let m;
      while ((m = imageUrlRegex.exec(script)) !== null) {
        urls.add(m[0].replace(/\\\//g, "/"));
      }
    }
    return Array.from(urls);
  }

  function shouldKeepImage(url) {
    const u = String(url || "").toLowerCase();
    if (!/^https?:\/\//.test(u)) return false;
    if (u.includes(".gif")) return false;
    if (/(logo|icon|avatar|qrcode|sprite|lazyload)/.test(u)) return false;
    return /(alicdn\.com|1688\.com|taobao\.com)/.test(u);
  }

  function probeImageSize(url) {
    return new Promise((resolve) => {
      let finished = false;
      const done = (value) => {
        if (finished) return;
        finished = true;
        resolve(value);
      };

      const img = new Image();
      img.referrerPolicy = "no-referrer";
      img.onload = () => done({ url, width: img.naturalWidth || 0, height: img.naturalHeight || 0 });
      img.onerror = () => done(null);
      img.src = url;

      setTimeout(() => done(null), 4500);
    });
  }

  async function collectImages(maxCount = 24, minSize = 500) {
    const candidates = new Set();

    document.querySelectorAll("img").forEach((img) => {
      const src = img.currentSrc || img.src || img.getAttribute("data-src") || "";
      const width = img.naturalWidth || img.width || 0;
      const height = img.naturalHeight || img.height || 0;
      if (!shouldKeepImage(src)) return;
      if (width >= minSize && height >= minSize) candidates.add(src);
    });

    const scriptImages = collectImageUrlsFromScripts(getScriptTexts());
    scriptImages.forEach((url) => {
      if (shouldKeepImage(url)) candidates.add(url);
    });

    const checked = [];
    for (const url of candidates) {
      const info = await probeImageSize(url);
      if (!info) continue;
      if (info.width >= minSize && info.height >= minSize) checked.push(info.url);
      if (checked.length >= maxCount) break;
    }

    return checked;
  }

  async function extractProductData() {
    const scriptTexts = getScriptTexts();

    const titleFromDom = pickText([
      "h1[data-spm-anchor-id*='title']",
      "[class*='product'] h1",
      "[class*='title'] h1",
      "h1.title-text",
      "h1.d-title",
      "h1"
    ]);

    const titleFromScript = extractTitleFromScripts(scriptTexts);
    const titleFromMeta = normalizeTitle(
      document.querySelector("meta[property='og:title']")?.getAttribute("content") ||
      document.querySelector("meta[name='title']")?.getAttribute("content") ||
      ""
    );
    const titleFromDoc = normalizeTitle(document.title);

    const titleCandidates = [titleFromScript, titleFromDom, titleFromMeta, titleFromDoc]
      .map((t) => normalizeTitle(t))
      .filter((t) => isLikelyProductTitle(t));

    const title = titleCandidates[0] || titleFromScript || titleFromDoc || "商品";

    const price = cleanText(
      document.querySelector(".price .value")?.textContent ||
      document.querySelector(".price-now")?.textContent ||
      document.querySelector(".price-value")?.textContent ||
      ""
    );

    const attributes = pickTexts([
      ".od-pc-attribute .attr-item",
      ".offer-attr-list li",
      ".sku-item",
      "[class*='sku'] [class*='item']",
      "table tr"
    ], 30);

    const detailPoints = pickTexts([
      ".detail-desc-decorate-richtext p",
      ".desc-lazyload-container p",
      "[class*='detail'] p",
      "[class*='desc'] li",
      "ul li"
    ], 50);

    const imageUrls = await collectImages(24, 500);

    return {
      sourceSite: "1688",
      pageUrl: location.href,
      title,
      price,
      attributes,
      detailPoints,
      metaDescription: cleanText(document.querySelector("meta[name='description']")?.getAttribute("content") || ""),
      imageUrls
    };
  }

  chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
    if (message?.type === "extractProductData") {
      extractProductData()
        .then((payload) => sendResponse({ ok: true, payload }))
        .catch((error) => sendResponse({ ok: false, error: String(error) }));
      return true;
    }
    return false;
  });
})();
