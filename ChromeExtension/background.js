// YoutubeDownloader 繁體中文版 — Chrome extension
// © 2026 林上恩. Sends pages and links to the desktop app through the ytdl-tw:// link
// that the app registers on Windows.

const SCHEME = "ytdl-tw";

function isWebUrl(url) {
  return typeof url === "string" && /^https?:\/\//i.test(url);
}

function buildLink(url, audioOnly) {
  return `${SCHEME}://download?url=${encodeURIComponent(url)}${audioOnly ? "&audio=1" : ""}`;
}

// Opening the link in the tab makes Chrome ask once whether to open the app
// ("Always allow" skips the question afterwards); the page itself stays put.
async function sendToApp(tabId, url, audioOnly) {
  if (!isWebUrl(url)) return false;
  await chrome.tabs.update(tabId, { url: buildLink(url, audioOnly) });
  return true;
}

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: "ytd-page",
      title: "用 YoutubeDownloader 下載這個頁面",
      contexts: ["page"],
    });
    chrome.contextMenus.create({
      id: "ytd-link",
      title: "用 YoutubeDownloader 下載這個連結",
      contexts: ["link"],
    });
    chrome.contextMenus.create({
      id: "ytd-media",
      title: "用 YoutubeDownloader 下載這個影片",
      contexts: ["video", "audio"],
    });
    chrome.contextMenus.create({
      id: "ytd-audio",
      title: "只下載音訊（MP3）",
      contexts: ["page", "link"],
    });
  });
});

chrome.contextMenus.onClicked.addListener((info, tab) => {
  if (!tab || tab.id === undefined) return;

  switch (info.menuItemId) {
    case "ytd-page":
      sendToApp(tab.id, info.pageUrl, false);
      break;
    case "ytd-link":
      sendToApp(tab.id, info.linkUrl, false);
      break;
    case "ytd-media":
      // blob:/data: sources can't be fetched by the app; the page link works instead
      sendToApp(tab.id, isWebUrl(info.srcUrl) ? info.srcUrl : info.pageUrl, false);
      break;
    case "ytd-audio":
      sendToApp(tab.id, info.linkUrl || info.pageUrl, true);
      break;
  }
});

// From the popup and the YouTube button
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type !== "ytd-download") return;

  const tabId = message.tabId ?? sender.tab?.id;
  if (tabId === undefined) {
    sendResponse({ ok: false });
    return;
  }

  sendToApp(tabId, message.url, !!message.audioOnly).then(
    (ok) => sendResponse({ ok }),
    () => sendResponse({ ok: false })
  );
  return true;
});
