using System;
using System.Collections.Frozen;
using System.Linq;

namespace YoutubeDownloader.Utils;

// Built-in ad / tracker / popup blocking for the embedded browser.
//
// Network level: every listed domain (and its subdomains) is made unresolvable inside the
// browser process through Chromium's --host-resolver-rules, so the requests never leave the PC.
// Page level: a script hides common ad containers, blocks scripted popups and skips YouTube ads.
public static class AdBlock
{
    private static readonly string[] Domains =
    [
        // Google ads & analytics
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "adservice.google.com",
        "pagead2.googlesyndication.com",
        "google-analytics.com",
        "googletagmanager.com",
        "googletagservices.com",
        "imasdk.googleapis.com",
        "2mdn.net",
        "admob.com",
        // Ad exchanges / SSPs / DSPs
        "adnxs.com",
        "adsrvr.org",
        "amazon-adsystem.com",
        "criteo.com",
        "criteo.net",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "indexww.com",
        "smartadserver.com",
        "yieldmo.com",
        "sharethrough.com",
        "33across.com",
        "bidswitch.net",
        "contextweb.com",
        "lijit.com",
        "sovrn.com",
        "teads.tv",
        "media.net",
        "adform.net",
        "adition.com",
        "adroll.com",
        "advertising.com",
        "spotxchange.com",
        "springserve.com",
        "districtm.io",
        "gumgum.com",
        "triplelift.com",
        "3lift.com",
        "zemanta.com",
        "yieldlab.net",
        "improvedigital.com",
        "e-planning.net",
        "adkernel.com",
        "adsafeprotected.com",
        "moatads.com",
        "doubleverify.com",
        // Content recommendation / native ads
        "taboola.com",
        "outbrain.com",
        "revcontent.com",
        "mgid.com",
        "content.ad",
        "nativo.com",
        // Popups / popunders / aggressive networks
        "popads.net",
        "popcash.net",
        "propellerads.com",
        "propellerclick.com",
        "onclickads.net",
        "onclkds.com",
        "adsterra.com",
        "adsterratech.com",
        "exoclick.com",
        "exosrv.com",
        "juicyads.com",
        "trafficjunky.net",
        "trafficstars.com",
        "hilltopads.net",
        "adcash.com",
        "clickadu.com",
        "admaven.com",
        "ad-maven.com",
        "popmyads.com",
        "richpush.co",
        "pushground.com",
        "a-ads.com",
        "coinzilla.com",
        "bitmedia.io",
        // Trackers / analytics
        "scorecardresearch.com",
        "quantserve.com",
        "quantcount.com",
        "hotjar.com",
        "mixpanel.com",
        "segment.io",
        "segment.com",
        "amplitude.com",
        "fullstory.com",
        "mouseflow.com",
        "crazyegg.com",
        "chartbeat.com",
        "chartbeat.net",
        "newrelic.com",
        "nr-data.net",
        "branch.io",
        "adjust.com",
        "appsflyer.com",
        "kochava.com",
        "bluekai.com",
        "krxd.net",
        "demdex.net",
        "omtrdc.net",
        "everesttech.net",
        "rlcdn.com",
        "agkn.com",
        "tapad.com",
        "bounceexchange.com",
        "addthis.com",
        "sharethis.com",
        "clarity.ms",
        "bat.bing.com",
        "ads.linkedin.com",
        "ads-twitter.com",
        "analytics.twitter.com",
        "static.ads-twitter.com",
        "connect.facebook.net",
        "an.facebook.com",
        "analytics.tiktok.com",
        "ads.tiktok.com",
        "ads.yahoo.com",
        "analytics.yahoo.com",
        "yandex.ru/ads",
        "mc.yandex.ru",
        "hm.baidu.com",
        "cnzz.com",
        "umeng.com",
        // Asia-specific ad networks
        "ad.gungho.jp",
        "i-mobile.co.jp",
        "adingo.jp",
        "nend.net",
        "microad.jp",
        "ad-stir.com",
        "adtdp.com",
        "tanx.com",
        "mmstat.com",
        "pos.baidu.com",
        "cpro.baidu.com",
        "ad.style",
        "clickforce.com.tw",
        "tagtoo.co",
        "onead.com.tw",
        "scupio.com",
        "vpon.com",
        "ad2iction.com",
    ];

    // Plain host names (the yandex entry has a path and is matched by the page script only)
    private static readonly FrozenSet<string> HostSet = Domains
        .Where(d => !d.Contains('/'))
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static int DomainCount => HostSet.Count;

    public static bool IsBlockedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        // Match the host itself and every parent domain
        var current = host.Trim('.');
        while (true)
        {
            if (HostSet.Contains(current))
                return true;

            var dot = current.IndexOf('.');
            if (dot < 0 || dot == current.Length - 1)
                return false;

            current = current[(dot + 1)..];
        }
    }

    // Chromium switch that sends blocked hosts to an unresolvable address
    public static string BrowserArguments { get; } =
        "--host-resolver-rules=\""
        + string.Join(",", HostSet.SelectMany(d => new[] { $"MAP {d} ~NOTFOUND", $"MAP *.{d} ~NOTFOUND" }))
        + "\"";

    // Injected into every page when blocking is on. Idempotent (guards with a window flag).
    public const string PageScript = """
        (() => {
          if (window.__ydAdBlock) return;
          window.__ydAdBlock = { blocked: 0 };
          const state = window.__ydAdBlock;

          const css = `
            ins.adsbygoogle, .adsbygoogle, [id^="google_ads_"], [id^="div-gpt-ad"], [data-ad-slot],
            [data-google-query-id], iframe[src*="doubleclick"], iframe[src*="googlesyndication"],
            .ad-container, .ad-banner, .ad-slot, .adunit, .ad-unit, .advert, .advertisement,
            [class*="sponsored-"], [aria-label="Advertisement"], .taboola, [id^="taboola-"],
            .OUTBRAIN, .ob-widget, .trc_rbox_container,
            ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, ytd-banner-promo-renderer,
            ytd-statement-banner-renderer, ytd-promoted-sparkles-web-renderer, ytd-promoted-video-renderer,
            ytd-display-ad-renderer, ytd-companion-slot-renderer, ytd-player-legacy-desktop-watch-ads-renderer,
            #masthead-ad, #player-ads, .ytp-ad-overlay-container, .ytp-ad-message-container,
            ytm-promoted-sparkles-web-renderer, ytd-rich-item-renderer:has(ytd-ad-slot-renderer)
            { display: none !important; }`;
          const style = document.createElement('style');
          style.textContent = css;
          (document.head || document.documentElement).appendChild(style);

          // Popups that weren't opened by a real click
          const nativeOpen = window.open;
          window.open = function (...args) {
            const active = navigator.userActivation ? navigator.userActivation.isActive : true;
            if (!active) { state.blocked++; return null; }
            return nativeOpen.apply(this, args);
          };

          // YouTube: skip / fast-forward video ads
          const skipYouTubeAds = () => {
            const player = document.querySelector('.html5-video-player');
            if (!player || !player.classList.contains('ad-showing')) return;
            const video = player.querySelector('video');
            if (video && isFinite(video.duration) && video.currentTime < video.duration - 0.1) {
              video.muted = true;
              video.currentTime = video.duration;
              state.blocked++;
            }
            const skip = document.querySelector('.ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-skip-ad-button');
            if (skip) skip.click();
          };
          if (location.hostname.endsWith('youtube.com')) setInterval(skipYouTubeAds, 300);

          // Remove ad nodes that slip through the stylesheet
          const sweep = () => {
            document.querySelectorAll('iframe').forEach(f => {
              const src = f.src || '';
              if (/doubleclick|googlesyndication|adservice|taboola|outbrain|exoclick|popads/i.test(src)) {
                f.remove(); state.blocked++;
              }
            });
          };
          setInterval(sweep, 1500);
        })();
        """;

    // Returns JSON describing playable media on the page plus the blocked counter.
    public const string MediaScanScript = """
        (() => {
          const out = new Set();
          const add = u => { try { if (u && !u.startsWith('blob:') && !u.startsWith('data:')) out.add(new URL(u, location.href).href); } catch (e) {} };
          document.querySelectorAll('video, audio').forEach(m => { add(m.currentSrc); add(m.src);
            m.querySelectorAll('source').forEach(s => add(s.src)); });
          document.querySelectorAll('meta[property="og:video"], meta[property="og:video:url"], meta[property="og:video:secure_url"]')
            .forEach(m => add(m.content));
          (performance.getEntriesByType('resource') || []).forEach(e => {
            if (/\.(m3u8|mpd|mp4|webm|m4a|mp3|flv)(\?|$)/i.test(e.name)) add(e.name);
          });
          const hasPlayer = document.querySelectorAll('video').length > 0;
          // Every video linked on a YouTube page (home, search, channel, playlist, related).
          // YouTube loads more as you scroll, so the list grows on later scans.
          const videos = new Map();
          if (/(^|\.)youtube\.com$/i.test(location.hostname)) {
            const current = new URL(location.href).searchParams.get('v');
            const ads = 'ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, ytd-promoted-video-renderer, ytd-promoted-sparkles-web-renderer';
            document.querySelectorAll('a[href*="/watch?v="], a[href*="/shorts/"]').forEach(a => {
              let u; try { u = new URL(a.getAttribute('href'), location.href); } catch (e) { return; }
              let id = u.searchParams.get('v'), shorts = false;
              if (!id) { const m = u.pathname.match(/^\/shorts\/([\w-]{11})/); if (m) { id = m[1]; shorts = true; } }
              if (!id || !/^[\w-]{11}$/.test(id) || id === current || a.closest(ads)) return;
              // Prefer the title attribute, then visible text; aria-label carries views/dates
              const clean = s => (s || '').replace(/\s+/g, ' ').trim();
              // Thumbnail links only contain the duration / badges, which are not titles
              const junk = s => !s || s.length >= 300 || /^[\d:\s]+$/.test(s) || s.length < 2;
              const txt = clean(a.textContent);
              // Card links that wrap the whole tile start with the duration badge glued to the
              // title ("6:32so long nerds…"); strip it (a real "3:15 PM" title keeps its space)
              const glued = txt.match(/^(?:(\d{1,2}):)?(\d{1,2}):(\d{2})(?=\S)/);
              const text = glued ? txt.slice(glued[0].length) : txt;
              // Best: the title element inside the link (playlist panel, compact and lockup tiles)
              const titleEl = a.querySelector('#video-title, .yt-lockup-metadata-view-model__title, h3, h4');
              const inner = titleEl ? clean(titleEl.getAttribute('title') || titleEl.textContent) : '';
              // A thumbnail link's text is only badges ("直播", "現正播放"…): last resort
              const isThumb = !!a.querySelector('img, yt-image, yt-thumbnail-view-model, ytd-thumbnail');
              const cands = [[4, inner], [3, clean(a.getAttribute('title'))], [isThumb ? 0.5 : 2, text], [1, clean(a.getAttribute('aria-label'))]]
                .sort((x, y) => y[0] - x[0]);
              const best = cands.find(c => !junk(c[1])) || [0, ''];
              // The thumbnail link's text is the duration overlay (e.g. 3:15:22)
              const tm = glued || (txt.length > 25 ? null : txt.match(/(?:^|\s)(?:(\d{1,2}):)?(\d{1,2}):(\d{2})(?:\s|$)/));
              const secs = tm ? (+(tm[1] || 0)) * 3600 + (+tm[2]) * 60 + (+tm[3]) : 0;
              let prev = videos.get(id);
              if (!prev) { prev = { id, shorts, title: best[1], rank: best[0], secs: 0 }; videos.set(id, prev); }
              // Higher-quality source wins; a tile link's text is the title glued to the channel
              // name and view count, so a shorter link text it contains is the bare title
              else if (best[0] > prev.rank || (best[0] === 2 && prev.rank === 2 && best[1].length < prev.title.length && prev.title.includes(best[1]))) { prev.title = best[1]; prev.rank = best[0]; }
              if (secs > 0 && !prev.secs) prev.secs = secs;
            });
          }
          // Name of the playlist a video is being played from (side panel on watch pages)
          const plEl = document.querySelector('ytd-playlist-panel-renderer #header-description h3, ytd-playlist-panel-renderer .title, ytm-playlist-panel-header-renderer .title');
          const playlistTitle = plEl ? plEl.textContent.replace(/\s+/g, ' ').trim() || null : null;
          return JSON.stringify({
            title: document.title,
            playlistTitle,
            url: location.href,
            hasPlayer,
            blocked: window.__ydAdBlock ? window.__ydAdBlock.blocked : 0,
            media: Array.from(out).slice(0, 40),
            videos: Array.from(videos.values()).slice(0, 500).map(v => ({ id: v.id, shorts: v.shorts, title: v.title, secs: v.secs }))
          });
        })();
        """;
}
