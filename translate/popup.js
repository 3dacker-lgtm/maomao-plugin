const el = {
  runBtn: document.getElementById("runBtn"),
  titleOut: document.getElementById("titleOut"),
  tagsOut: document.getElementById("tagsOut"),
  descOut: document.getElementById("descOut"),
  status: document.getElementById("status")
};

function setStatus(text, type = "") {
  el.status.textContent = text;
  el.status.className = `status ${type}`.trim();
}

function sendToBackground(message) {
  return new Promise((resolve) => {
    chrome.runtime.sendMessage(message, resolve);
  });
}

function sendToTab(tabId, message) {
  return new Promise((resolve) => {
    chrome.tabs.sendMessage(tabId, message, resolve);
  });
}

async function run() {
  try {
    setStatus("正在抓取页面信息...");
    const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
    const tab = tabs[0];
    if (!tab?.id || !tab.url?.includes("1688.com")) {
      setStatus("请先打开 1688 商品详情页", "error");
      return;
    }

    const extracted = await sendToTab(tab.id, { type: "extractProductData" });
    if (!extracted?.ok) {
      throw new Error(extracted?.error || "抓取失败");
    }

    setStatus("正在使用 Google 翻译生成俄语文案...");
    const generated = await sendToBackground({
      type: "generateOzonRussian",
      payload: extracted.payload
    });

    if (!generated?.ok) {
      throw new Error(generated?.error || "生成失败");
    }

    el.titleOut.value = generated.payload.title_ru || "";
    el.tagsOut.value = (generated.payload.tags_ru || []).join(", ");
    el.descOut.value = generated.payload.description_ru || "";
    setStatus("生成完成", "success");
  } catch (error) {
    setStatus(`错误: ${error.message || String(error)}`, "error");
  }
}

async function copyField(type) {
  const text =
    type === "title"
      ? el.titleOut.value
      : type === "tags"
        ? el.tagsOut.value
        : el.descOut.value;

  if (!text) {
    setStatus("没有可复制内容", "error");
    return;
  }

  await navigator.clipboard.writeText(text);
  setStatus("已复制", "success");
}

el.runBtn.addEventListener("click", run);
document.querySelectorAll(".copy").forEach((btn) => {
  btn.addEventListener("click", () => copyField(btn.dataset.copy));
});
