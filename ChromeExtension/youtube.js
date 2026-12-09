// YoutubeDownloader 繁體中文版 — download button on YouTube video pages
// © 2026 林上恩
(() => {
  const BUTTON_ID = "ytd-tw-download";

  function isVideoPage() {
    return location.pathname === "/watch" || location.pathname.startsWith("/shorts/");
  }

  function send(audioOnly) {
    chrome.runtime.sendMessage({ type: "ytd-download", url: location.href, audioOnly });
  }

  function makeButton() {
    const wrap = document.createElement("div");
    wrap.id = BUTTON_ID;
    wrap.innerHTML = `
      <button class="ytd-tw-main" title="用 YoutubeDownloader 下載這部影片">
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 20h14v-2H5v2zm7-18v10.17l-3.59-3.58L7 10l5 5 5-5-1.41-1.41L13 12.17V2h-1z"/></svg>
        <span>下載</span>
      </button>
      <button class="ytd-tw-audio" title="只下載音訊（MP3）">
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3v10.55A4 4 0 1 0 14 17V7h4V3h-6z"/></svg>
      </button>`;
    wrap.querySelector(".ytd-tw-main").addEventListener("click", () => send(false));
    wrap.querySelector(".ytd-tw-audio").addEventListener("click", () => send(true));
    return wrap;
  }

  function update() {
    const existing = document.getElementById(BUTTON_ID);
    if (isVideoPage()) {
      if (!existing) document.body.appendChild(makeButton());
    } else if (existing) {
      existing.remove();
    }
  }

  // YouTube is a single-page app: react to its own navigation event
  window.addEventListener("yt-navigate-finish", update);
  update();
})();
