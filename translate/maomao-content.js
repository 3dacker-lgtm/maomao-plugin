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

  function truncate(text, max = 2000) {
    const value = String(text || "");
    return value.length > max ? `${value.slice(0, max)}...` : value;
  }

  function clampArray(values, maxCount = 30, maxLen = 240) {
    const seen = new Set();
    for (const item of values || []) {
      const text = cleanText(item);
      if (!text || seen.has(text)) continue;
      seen.add(text.length > maxLen ? `${text.slice(0, maxLen)}...` : text);
      if (seen.size >= maxCount) break;
    }
    return Array.from(seen);
  }

  function pickFirstText(selectors) {
    for (const selector of selectors) {
      const node = document.querySelector(selector);
      const value = cleanText(node?.textContent || "");
      if (value) return value;
    }
    return "";
  }

  function pickFirstAttr(selectors, attr) {
    for (const selector of selectors) {
      const node = document.querySelector(selector);
      const value = cleanText(node?.getAttribute?.(attr) || "");
      if (value) return value;
    }
    return "";
  }

  function extractBreadcrumb() {
    const candidates = [];
    document.querySelectorAll(
      ".breadcrumb a, .breadcrumb span, .mod-detail-breadcrumb a, .mod-detail-breadcrumb span, [class*='breadcrumb'] a, [class*='breadcrumb'] span"
    ).forEach((node) => {
      const txt = cleanText(node?.textContent || "");
      if (txt && txt.length <= 80) candidates.push(txt);
    });
    return clampArray(candidates, 12, 80);
  }

  function extractSkuOptions() {
    const items = [];
    document
      .querySelectorAll(
        ".sku-item, .sku-item-wrapper, .prop-item, [class*='sku'] li, [class*='sku'] [role='option'], [class*='spec'] li"
      )
      .forEach((node) => {
        const txt = cleanText(node?.textContent || "");
        if (txt && txt.length <= 120) items.push(txt);
      });
    return clampArray(items, 80, 120);
  }

  function extractDetailHtmlSnippet() {
    const selectors = [
      ".detail-desc-decorate-richtext",
      ".desc-lazyload-container",
      "[class*='detail-content']",
      "[class*='desc-content']",
      "#mod-detail-description"
    ];
    for (const selector of selectors) {
      const node = document.querySelector(selector);
      if (!node) continue;
      const html = String(node.innerHTML || "").replace(/\s+/g, " ").trim();
      if (html) return truncate(html, 14000);
    }
    return "";
  }

  function extractTextBlocks() {
    const blocks = [];
    document.querySelectorAll("p, li, td, span").forEach((node) => {
      const txt = cleanText(node?.textContent || "");
      if (!txt) return;
      if (txt.length < 3 || txt.length > 180) return;
      blocks.push(txt);
    });
    return clampArray(blocks, 500, 180);
  }

  function extractMinOrderAndUnit(textBlocks, scriptTexts) {
    const text = `${(textBlocks || []).join(" | ")} | ${(scriptTexts || []).slice(0, 10).join(" | ")}`;
    const moqMatch =
      text.match(/(?:起订|起批|最低起订|最小起订|min(?:imum)?\s*order)\D{0,6}(\d{1,6}(?:\.\d+)?)/i) ||
      text.match(/(\d{1,6}(?:\.\d+)?)\s*(?:件起批|件|个起批|个|套起批|套|pcs|piece(?:s)?)/i);
    const unitMatch = text.match(/(?:单位|计量单位|规格单位)\D{0,8}([^\s|,，;；]{1,10})/i) || text.match(/\d+\s*(件|个|套|箱|包|PCS|pcs|piece(?:s)?)/);
    return {
      minOrderQty: moqMatch?.[1] ? String(moqMatch[1]) : "",
      unit: unitMatch?.[1] ? cleanText(unitMatch[1]) : ""
    };
  }

  function extractVideoUrls(scriptTexts) {
    const urls = new Set();
    document.querySelectorAll("video source, video").forEach((node) => {
      const src = cleanText(node.getAttribute("src") || node.getAttribute("data-src") || "");
      if (/^https?:\/\//i.test(src)) urls.add(src);
    });
    const re = /https?:\\?\/\\?\/[^"'\s]+\.(?:mp4|m3u8)(?:\?[^"'\s]*)?/gi;
    for (const s of scriptTexts || []) {
      let m;
      while ((m = re.exec(s)) !== null) {
        urls.add(m[0].replace(/\\\//g, "/"));
      }
    }
    return Array.from(urls).slice(0, 8);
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
    const titleRegex = /"(?:offerTitle|title|name)"\s*:\s*"([^"\\]*(?:\\.[^"\\]*)*)"/g;

    for (const block of scriptTexts) {
      let match;
      while ((match = subjectRegex.exec(block)) !== null) {
        const value = normalizeTitle(decodeUnicodeEscapes(match[1]));
        if (isLikelyProductTitle(value)) candidates.push({ value, score: 100 });
      }
      while ((match = titleRegex.exec(block)) !== null) {
        const value = normalizeTitle(decodeUnicodeEscapes(match[1]));
        if (isLikelyProductTitle(value)) candidates.push({ value, score: 10 });
      }
    }

    candidates.sort((a, b) => b.score - a.score || b.value.length - a.value.length);
    return candidates[0]?.value || "";
  }

  function collectImageUrlsFromScripts(scriptTexts) {
    const urls = new Set();
    const imageUrlRegex = /https?:\\?\/\\?\/[^"'\s]+\.(?:jpg|jpeg|png|webp)(?:\?[^"'\s]*)?/gi;

    for (const script of scriptTexts) {
      let match;
      while ((match = imageUrlRegex.exec(script)) !== null) {
        urls.add(match[0].replace(/\\\//g, "/"));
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
      if (shouldKeepImage(src) && width >= minSize && height >= minSize) {
        candidates.add(src);
      }
    });

    collectImageUrlsFromScripts(getScriptTexts()).forEach((url) => {
      if (shouldKeepImage(url)) candidates.add(url);
    });

    const checked = [];
    for (const url of candidates) {
      const info = await probeImageSize(url);
      if (info && info.width >= minSize && info.height >= minSize) {
        checked.push(info.url);
      }
      if (checked.length >= maxCount) break;
    }
    return checked;
  }

  async function extractProductData() {
    const scriptTexts = getScriptTexts();
    const textBlocks = extractTextBlocks();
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
    const title = [titleFromScript, titleFromDom, titleFromMeta, titleFromDoc].find((t) => isLikelyProductTitle(t)) || "商品";

    const price = cleanText(
      document.querySelector(".price .value")?.textContent ||
      document.querySelector(".price-now")?.textContent ||
      document.querySelector(".price-value")?.textContent ||
      ""
    );

    const priceRange = pickFirstText([
      ".price .price-range",
      ".price-range",
      "[class*='priceRange']",
      "[class*='price-range']",
      "[class*='price'] [class*='range']"
    ]);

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

    const shopName = pickFirstText([
      ".company-name",
      ".shop-name",
      "[class*='companyName']",
      "[class*='shopName']",
      "a[href*='shop.1688.com']"
    ]);
    const shopUrl = pickFirstAttr(
      ["a[href*='shop.1688.com']", "a[href*='1688.com/page/offerlist.htm']"],
      "href"
    );
    const categoryBreadcrumb = extractBreadcrumb();
    const freightInfo = pickFirstText([
      ".freight-price",
      ".delivery",
      "[class*='freight']",
      "[class*='delivery']",
      "[data-role='freight']"
    ]);
    const skuOptions = extractSkuOptions();
    const detailHtmlSnippet = extractDetailHtmlSnippet();
    const { minOrderQty, unit } = extractMinOrderAndUnit(textBlocks, scriptTexts);
    const videoUrls = extractVideoUrls(scriptTexts);

    const scriptSnippets = clampArray(
      scriptTexts
        .filter((x) => /offer|sku|price|subject|title|detail|props|freight|delivery/i.test(x))
        .map((x) => truncate(x.replace(/\s+/g, " "), 1200)),
      10,
      1200
    );

    return {
      sourceSite: "1688",
      collectedAt: new Date().toISOString(),
      pageUrl: location.href,
      title,
      price,
      priceRange,
      shopName,
      shopUrl,
      categoryBreadcrumb,
      minOrderQty,
      unit,
      freightInfo,
      attributes,
      detailPoints,
      skuOptions,
      metaDescription: cleanText(document.querySelector("meta[name='description']")?.getAttribute("content") || ""),
      detailHtmlSnippet,
      videoUrls,
      imageUrls: await collectImages(24, 500),
      textBlocks: clampArray(textBlocks, 180, 180),
      scriptSnippets
    };
  }

  function tryClickAddToCart() {
    const selectors = [
      "#J_AddCart",
      ".do-cart",
      ".add-cart",
      "button[title*='购物车']",
      "button[title*='加入']"
    ];
    for (const selector of selectors) {
      const button = document.querySelector(selector);
      if (button) {
        button.click();
        return true;
      }
    }
    return false;
  }

  chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
    if (message?.type === "extractProductData") {
      extractProductData()
        .then((payload) => sendResponse({ ok: true, payload }))
        .catch((error) => sendResponse({ ok: false, error: String(error) }));
      return true;
    }

    if (message?.type === "collectData") {
      extractProductData()
        .then((payload) => chrome.runtime.sendMessage({ type: "reportData", payload }))
        .then(() => sendResponse({ ok: true }))
        .catch((error) => sendResponse({ ok: false, error: String(error) }));
      return true;
    }

    if (message?.type === "addToCart") {
      const ok = tryClickAddToCart();
      sendResponse(ok ? { ok: true } : { ok: false, error: "Add to cart button not found" });
      return true;
    }

    return false;
  });
})();
