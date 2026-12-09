// © 2026 林上恩
const $ = (id) => document.getElementById(id);

(async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  const url = tab?.url ?? "";
  const isWeb = /^https?:\/\//i.test(url);

  $("title").textContent = tab?.title || "（沒有標題）";
  try {
    $("host").textContent = isWeb ? new URL(url).hostname : url;
  } catch {
    $("host").textContent = url;
  }

  if (!isWeb) {
    $("video").disabled = true;
    $("audio").disabled = true;
    $("unsupported").classList.remove("hidden");
    return;
  }

  const send = async (audioOnly) => {
    const result = await chrome.runtime.sendMessage({
      type: "ytd-download",
      tabId: tab.id,
      url,
      audioOnly,
    });

    if (result?.ok) {
      $("sent").classList.remove("hidden");
      setTimeout(() => window.close(), 1200);
    }
  };

  $("video").addEventListener("click", () => send(false));
  $("audio").addEventListener("click", () => send(true));
})();
