// YoutubeDownloader 繁體中文版 — download buttons on YouTube video pages
// © 2026 林上恩
//
// The buttons live inside YouTube's own button rows so they never cover the video or the
// player controls:
//   - watch page: left of like / share, under the video
//   - full screen: in the player's quick-action row
//   - Shorts: in the action column beside the short
(() => {
  const MARK = "data-ytd-tw";

  // Built from DOM calls, not HTML strings: YouTube enforces Trusted Types
  const SVG_NS = "http://www.w3.org/2000/svg";
  const PATH_DOWNLOAD = "M5 20h14v-2H5v2zm7-18v10.17l-3.59-3.58L7 10l5 5 5-5-1.41-1.41L13 12.17V2h-1z";
  const PATH_AUDIO = "M12 3v10.55A4 4 0 1 0 14 17V7h4V3h-6z";

  const TITLE_VIDEO = "用 YoutubeDownloader 下載這部影片";
  const TITLE_AUDIO = "用 YoutubeDownloader 只下載音訊";

  function isVideoPage() {
    return location.pathname === "/watch" || location.pathname.startsWith("/shorts/");
  }

  // Only the video itself, not the playlist / mix it was opened from
  function currentUrl() {
    if (location.pathname.startsWith("/shorts/")) return location.origin + location.pathname;
    const id = new URLSearchParams(location.search).get("v");
    return id ? `https://www.youtube.com/watch?v=${id}` : location.href;
  }

  function send(audioOnly) {
    chrome.runtime.sendMessage({ type: "ytd-download", url: currentUrl(), audioOnly });
  }

  function icon(d) {
    const svg = document.createElementNS(SVG_NS, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("aria-hidden", "true");
    const path = document.createElementNS(SVG_NS, "path");
    path.setAttribute("d", d);
    svg.appendChild(path);
    return svg;
  }

  function button(audioOnly, className, label) {
    const b = document.createElement("button");
    b.type = "button";
    if (className) b.className = className;
    b.title = audioOnly ? TITLE_AUDIO : TITLE_VIDEO;
    b.setAttribute("aria-label", b.title);
    b.appendChild(icon(audioOnly ? PATH_AUDIO : PATH_DOWNLOAD));
    if (label) {
      const span = document.createElement("span");
      span.textContent = label;
      b.appendChild(span);
    }
    b.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      send(audioOnly);
    });
    return b;
  }

  function group(kind, className, ...children) {
    const wrap = document.createElement("div");
    wrap.setAttribute(MARK, kind);
    wrap.className = className;
    wrap.append(...children);
    return wrap;
  }

  // Watch page: a split pill shaped like YouTube's own "分享" button
  const makeWatchButtons = () =>
    group("watch", "ytd-tw-pill", button(false, "", "下載"), button(true, ""));

  // Full screen: two round icon buttons like the player's like / share buttons
  const makeFullscreenButtons = () =>
    group("fullscreen", "ytd-tw-round-row", button(false, "ytd-tw-round"), button(true, "ytd-tw-round"));

  // Shorts: one labelled round button in the action column
  const makeShortsButton = () => {
    const label = document.createElement("span");
    label.textContent = "下載";
    return group("shorts", "ytd-tw-shorts", button(false, "ytd-tw-round"), label);
  };

  function ensure(container, kind, make, place) {
    if (!container || container.querySelector(`:scope > [${MARK}="${kind}"]`)) return;
    place(container, make());
  }

  function update() {
    const onVideo = isVideoPage();

    // Remove anything left from an older version or from a page we navigated away from
    document.querySelectorAll(`#ytd-tw-download, [${MARK}]`).forEach((node) => {
      if (!onVideo || node.id === "ytd-tw-download") node.remove();
    });
    if (!onVideo) return;

    // The row holding like / share (#actions-inner itself stacks its children)
    ensure(
      document.querySelector("ytd-watch-metadata #menu ytd-menu-renderer"),
      "watch",
      makeWatchButtons,
      (container, node) => container.insertBefore(node, container.firstChild)
    );

    ensure(
      document.querySelector("#movie_player .ytp-fullscreen-quick-actions yt-player-quick-action-buttons"),
      "fullscreen",
      makeFullscreenButtons,
      (container, node) => container.appendChild(node)
    );

    document.querySelectorAll("ytd-shorts reel-action-bar-view-model").forEach((bar) =>
      ensure(bar, "shorts", makeShortsButton, (container, node) => {
        // Just above "分享" when it can be found, otherwise at the end
        const share = [...container.children].find((child) =>
          /分享|share/i.test(child.querySelector("button")?.getAttribute("aria-label") ?? "")
        );
        container.insertBefore(node, share ?? null);
      })
    );
  }

  // YouTube re-renders its button rows often; put the buttons back when that happens,
  // at most once per frame
  let scheduled = false;
  function schedule() {
    if (scheduled) return;
    scheduled = true;
    requestAnimationFrame(() => {
      scheduled = false;
      update();
    });
  }

  window.addEventListener("yt-navigate-finish", schedule);
  new MutationObserver(schedule).observe(document.documentElement, { childList: true, subtree: true });
  update();
})();
