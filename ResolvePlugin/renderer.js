// Panel UI: link box, downloaded list, preview (video, or waveform for sound) and actions.
'use strict';

const $ = (id) => document.getElementById(id);

const ui = {
    project: $('project'),
    url: $('url'),
    mode: $('mode'),
    grab: $('grab'),
    form: $('fetchForm'),
    notice: $('notice'),
    noticeText: $('noticeText'),
    chooseApp: $('chooseApp'),
    jobs: $('jobs'),
    items: $('items'),
    empty: $('empty'),
    placeholder: $('placeholder'),
    video: $('video'),
    audio: $('audio'),
    wave: $('wave'),
    play: $('play'),
    playIcon: $('playIcon'),
    seek: $('seek'),
    time: $('time'),
    name: $('name'),
    meta: $('meta'),
    addPool: $('addPool'),
    addTimeline: $('addTimeline'),
    addAudio: $('addAudio'),
    reveal: $('reveal'),
    remove: $('remove'),
    foot: $('foot'),
    toast: $('toast'),
};

const PLAY = 'M8 5.5v13l10.5-6.5z';
const PAUSE = 'M7 5h3.5v14H7zM13.5 5H17v14h-3.5z';

let state = null;
let items = [];
let selectedId = null;
let audioOnly = false;
let renderedKey = '';
let waveform = null; // { id, peaks }
const jobs = new Map();

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function formatTime(seconds) {
    if (!Number.isFinite(seconds) || seconds < 0) return '0:00';
    const s = Math.floor(seconds % 60);
    const m = Math.floor(seconds / 60) % 60;
    const h = Math.floor(seconds / 3600);
    const ss = String(s).padStart(2, '0');
    return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${ss}` : `${m}:${ss}`;
}

function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text != null) node.textContent = text;
    return node;
}

function svg(pathData, className) {
    const ns = 'http://www.w3.org/2000/svg';
    const node = document.createElementNS(ns, 'svg');
    node.setAttribute('viewBox', '0 0 24 24');
    node.setAttribute('aria-hidden', 'true');
    if (className) node.setAttribute('class', className);
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', pathData);
    node.appendChild(p);
    return node;
}

const ICON_MOVIE = 'M4 5h16v14H4zM4 9h16M4 15h16M8 5v4M16 5v4M8 15v4M16 15v4';
const ICON_WAVE = 'M3 12h2l2-6 3 12 3-9 2 6 2-3h4';
const ICON_CHECK = 'M5 12.5l4 4 10-10';

let toastTimer = null;
function toast(message, kind) {
    ui.toast.textContent = message;
    ui.toast.className = 'toast' + (kind ? ' ' + kind : '');
    ui.toast.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => (ui.toast.hidden = true), kind === 'error' ? 6000 : 3200);
}

function selected() {
    return items.find((i) => i.id === selectedId) || null;
}

function kindLabel(item) {
    return item.kind === 'audio' ? '音軌' : '影片';
}

function describe(item) {
    const parts = [];
    if (item.duration) parts.push(formatTime(item.duration));
    const ext = (item.file.split('.').pop() || '').toUpperCase();
    parts.push(item.kind === 'audio' ? `${ext} 音訊` : `${ext} 影片`);
    if (!item.exists) parts.push('檔案已不存在');
    return parts.join(' · ');
}

// ---------------------------------------------------------------------------
// State
// ---------------------------------------------------------------------------

function showNotice(text, options = {}) {
    ui.notice.hidden = !text;
    ui.noticeText.textContent = text || '';
    ui.notice.classList.toggle('error', !!options.error);
    ui.chooseApp.hidden = !options.chooseApp;
}

function applyState(next) {
    state = next;
    ui.project.textContent = '專案：' + (state.projectName || '—');

    if (!state.resolveConnected) {
        showNotice('連不上 DaVinci Resolve。請從 Resolve 的「工作區 → Workflow Integrations」開啟這個面板。', { error: true });
    } else if (!state.projectName) {
        showNotice('請先在 DaVinci Resolve 開啟一個專案。');
    } else if (!state.app.exePath) {
        showNotice('找不到 YoutubeDownloader。請先安裝它並開啟一次，或手動指定程式位置。', { error: true, chooseApp: true });
    } else if (state.app.needsUpdate) {
        showNotice(`YoutubeDownloader 版本太舊（${state.app.version || '?'}），請更新到 2.1.0 以上。`, { error: true, chooseApp: true });
    } else {
        showNotice('');
    }

    ui.foot.textContent = state.projectDir
        ? `匯入到媒體池的「YouTube」資料夾，檔案存在：${state.projectDir}`
        : '匯入到媒體池的「YouTube」資料夾，檔案存在專案的素材資料夾';

    items = state.items;
    const key = (state.projectName || '') + '|' + items.map((i) => [i.id, i.exists, i.inMediaPool, i.duration].join(':')).join(',');
    if (key !== renderedKey) {
        renderedKey = key;
        if (selectedId && !selected()) selectedId = null;
        renderItems();
        renderDetail(false);
    }
    updateGrab();
}

async function refresh() {
    try {
        applyState(await window.ytd.state());
    } catch (error) {
        showNotice(error.message, { error: true });
    }
}

function updateGrab() {
    const ready = state && state.resolveConnected && state.projectName && state.app.ok;
    ui.grab.disabled = !ready;
}

// ---------------------------------------------------------------------------
// List
// ---------------------------------------------------------------------------

function renderItems() {
    ui.items.replaceChildren();
    for (const item of items) {
        const row = el('div', 'row' + (item.id === selectedId ? ' sel' : '') + (item.exists ? '' : ' missing'));
        row.dataset.id = item.id;
        row.tabIndex = 0;

        const th = el('div', 'th' + (item.kind === 'audio' ? ' audio' : ''));
        if (item.kind === 'video' && item.exists) {
            const thumb = document.createElement('video');
            thumb.muted = true;
            thumb.preload = 'metadata';
            thumb.src = item.url + '#t=1';
            th.appendChild(thumb);
        } else {
            th.appendChild(svg(item.kind === 'audio' ? ICON_WAVE : ICON_MOVIE));
        }

        const info = el('div', 'info');
        info.appendChild(el('div', 'title', item.title));
        info.appendChild(el('div', 'muted', describe(item)));

        row.append(th, info);
        if (item.inMediaPool) {
            const mark = svg(ICON_CHECK, 'pool');
            mark.setAttribute('aria-label', '已在媒體池');
            const wrap = el('span');
            wrap.title = '已在媒體池';
            wrap.appendChild(mark);
            row.appendChild(wrap);
        }
        row.appendChild(el('span', 'tag ' + (item.kind === 'audio' ? 'a' : 'v'), kindLabel(item)));

        row.addEventListener('click', () => select(item.id));
        row.addEventListener('keydown', (e) => {
            if (e.key === 'Enter') select(item.id);
        });
        ui.items.appendChild(row);
    }
    ui.empty.hidden = items.length > 0 || jobs.size > 0;
}

function renderJobs() {
    ui.jobs.replaceChildren();
    for (const job of jobs.values()) {
        const row = el('div', 'row job' + (job.state === 'failed' ? ' failed' : ''));
        const th = el('div', 'th' + (job.audioOnly ? ' audio' : ''));
        th.appendChild(svg(job.audioOnly ? ICON_WAVE : ICON_MOVIE));

        const info = el('div', 'info');
        info.appendChild(el('div', 'title', job.title || job.url));

        if (job.state === 'failed') {
            info.appendChild(el('div', 'muted', '失敗：' + (job.error || '')));
        } else {
            const pct = Math.round((job.progress || 0) * 100);
            info.appendChild(el('div', 'muted', job.progress > 0 ? `下載中 ${pct}%` : '準備中…'));
            const bar = el('div', 'progress' + (job.progress > 0 ? '' : ' indeterminate'));
            const fill = el('div');
            fill.style.width = pct + '%';
            bar.appendChild(fill);
            info.appendChild(bar);
        }

        const action = el('button', 'link', job.state === 'failed' ? '關閉' : '取消');
        action.addEventListener('click', (e) => {
            e.stopPropagation();
            if (job.state === 'failed') {
                jobs.delete(job.id);
                renderJobs();
            } else {
                window.ytd.cancel(job.id).catch(() => {});
            }
        });

        row.append(th, info, el('span', 'tag ' + (job.audioOnly ? 'a' : 'v'), job.audioOnly ? '音軌' : '影片'), action);
        ui.jobs.appendChild(row);
    }
    ui.empty.hidden = items.length > 0 || jobs.size > 0;
}

// ---------------------------------------------------------------------------
// Preview
// ---------------------------------------------------------------------------

function activeMedia() {
    const item = selected();
    if (!item) return null;
    return item.kind === 'audio' ? ui.audio : ui.video;
}

function stopMedia() {
    for (const media of [ui.video, ui.audio]) {
        media.pause();
        media.removeAttribute('src');
        media.load();
    }
}

function select(id) {
    if (selectedId === id) return;
    selectedId = id;
    for (const row of ui.items.children) row.classList.toggle('sel', row.dataset.id === id);
    renderDetail(true);
}

function renderDetail(reload) {
    const item = selected();
    const has = !!item;
    const exists = has && item.exists;

    ui.name.textContent = has ? item.title : '選一個素材來預覽';
    ui.meta.textContent = has ? describe(item) : '';
    ui.addPool.disabled = !exists;
    ui.addTimeline.disabled = !exists;
    ui.addAudio.disabled = !exists || item.kind === 'audio';
    ui.addAudio.title = has && item.kind === 'audio' ? '這個素材本來就只有音軌' : '只把聲音加到時間軸';
    ui.addPool.title = has && item.inMediaPool ? '已在媒體池（再按一次會選取現有的）' : '';
    ui.reveal.disabled = !exists;
    ui.remove.disabled = !has;

    if (!reload) return;

    stopMedia();
    waveform = null;
    ui.placeholder.hidden = exists;
    ui.video.hidden = !(exists && item.kind === 'video');
    ui.wave.hidden = !(exists && item.kind === 'audio');
    ui.play.disabled = !exists;
    ui.seek.disabled = !exists;
    ui.seek.value = 0;
    ui.time.textContent = '0:00 / ' + formatTime(has ? item.duration : 0);
    setPlayIcon(false);

    if (!exists) return;

    const media = activeMedia();
    media.src = item.url;
    if (item.kind === 'audio') loadWaveform(item);
}

function setPlayIcon(playing) {
    ui.playIcon.setAttribute('d', playing ? PAUSE : PLAY);
}

async function loadWaveform(item) {
    drawWave();
    try {
        const bytes = await window.ytd.readAudio(item.id);
        if (!bytes || selectedId !== item.id) return;
        const context = new AudioContext();
        const buffer = await context.decodeAudioData(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength));
        context.close();

        const bins = 1200;
        const peaks = new Float32Array(bins);
        const step = Math.max(1, Math.floor(buffer.length / bins));
        for (let c = 0; c < buffer.numberOfChannels; c++) {
            const data = buffer.getChannelData(c);
            for (let b = 0; b < bins; b++) {
                let max = 0;
                const start = b * step;
                const end = Math.min(data.length, start + step);
                for (let i = start; i < end; i += 4) {
                    const v = Math.abs(data[i]);
                    if (v > max) max = v;
                }
                if (max > peaks[b]) peaks[b] = max;
            }
        }
        let top = 0;
        for (const p of peaks) top = Math.max(top, p);
        if (top > 0) for (let b = 0; b < bins; b++) peaks[b] /= top;

        if (selectedId === item.id) {
            waveform = { id: item.id, peaks };
            drawWave();
        }
    } catch {
        // No waveform; playback still works
    }
}

function drawWave() {
    const canvas = ui.wave;
    if (canvas.hidden) return;
    const ratio = window.devicePixelRatio || 1;
    const width = Math.max(1, Math.round(canvas.clientWidth * ratio));
    const height = Math.max(1, Math.round(canvas.clientHeight * ratio));
    if (canvas.width !== width || canvas.height !== height) {
        canvas.width = width;
        canvas.height = height;
    }
    const g = canvas.getContext('2d');
    g.clearRect(0, 0, width, height);

    const mid = height / 2;
    const played = ui.audio.duration ? ui.audio.currentTime / ui.audio.duration : 0;

    if (!waveform) {
        g.fillStyle = '#3a3a40';
        g.fillRect(0, mid - ratio / 2, width, ratio);
        return;
    }

    const bar = 2 * ratio;
    const gap = 1 * ratio;
    const count = Math.floor(width / (bar + gap));
    const peaks = waveform.peaks;
    for (let i = 0; i < count; i++) {
        const from = Math.floor((i / count) * peaks.length);
        const to = Math.max(from + 1, Math.floor(((i + 1) / count) * peaks.length));
        let peak = 0;
        for (let p = from; p < to; p++) peak = Math.max(peak, peaks[p]);
        const h = Math.max(ratio, peak * (height * 0.8));
        g.fillStyle = i / count < played ? '#f0c27a' : '#6b5a3c';
        g.fillRect(i * (bar + gap), mid - h / 2, bar, h);
    }
}

function updateTransport() {
    const media = activeMedia();
    if (!media) return;
    const duration = media.duration;
    if (Number.isFinite(duration) && duration > 0) {
        ui.seek.value = Math.round((media.currentTime / duration) * 1000);
        ui.time.textContent = `${formatTime(media.currentTime)} / ${formatTime(duration)}`;
    }
    if (media === ui.audio) drawWave();
}

for (const media of [ui.video, ui.audio]) {
    media.addEventListener('timeupdate', updateTransport);
    media.addEventListener('play', () => setPlayIcon(true));
    media.addEventListener('pause', () => setPlayIcon(false));
    media.addEventListener('ended', () => setPlayIcon(false));
    media.addEventListener('loadedmetadata', () => {
        updateTransport();
        const item = selected();
        if (item && media === activeMedia() && Number.isFinite(media.duration) && !item.duration) {
            item.duration = media.duration;
            ui.meta.textContent = describe(item);
            window.ytd.setDuration(item.id, media.duration).catch(() => {});
        }
    });
    media.addEventListener('error', () => {
        if (media === activeMedia() && media.getAttribute('src')) toast('無法預覽這個檔案（仍可加入媒體池）。', 'error');
    });
}

function togglePlay() {
    const media = activeMedia();
    if (!media || ui.play.disabled) return;
    if (media.paused) media.play().catch(() => {});
    else media.pause();
}

ui.play.addEventListener('click', togglePlay);
ui.video.addEventListener('click', togglePlay);
ui.seek.addEventListener('input', () => {
    const media = activeMedia();
    if (media && Number.isFinite(media.duration)) media.currentTime = (ui.seek.value / 1000) * media.duration;
});
ui.wave.addEventListener('click', (e) => {
    if (!Number.isFinite(ui.audio.duration)) return;
    const rect = ui.wave.getBoundingClientRect();
    ui.audio.currentTime = ((e.clientX - rect.left) / rect.width) * ui.audio.duration;
    drawWave();
});
window.addEventListener('resize', drawWave);
document.addEventListener('keydown', (e) => {
    if (e.code === 'Space' && e.target === document.body) {
        e.preventDefault();
        togglePlay();
    }
});

// ---------------------------------------------------------------------------
// Actions
// ---------------------------------------------------------------------------

ui.mode.addEventListener('click', (e) => {
    const button = e.target.closest('button');
    if (!button) return;
    audioOnly = button.dataset.audio === '1';
    for (const b of ui.mode.children) {
        b.classList.toggle('on', b === button);
        b.setAttribute('aria-checked', String(b === button));
    }
});

ui.form.addEventListener('submit', async (e) => {
    e.preventDefault();
    const url = ui.url.value.trim();
    if (!url) {
        ui.url.focus();
        return;
    }
    ui.url.value = '';
    try {
        const result = await window.ytd.fetch(url, audioOnly);
        await refresh();
        select(result.item.id);
        if (result.importError) toast('已下載，但匯入媒體池失敗：' + result.importError, 'error');
        else toast(`「${result.item.title}」已匯入媒體池的 YouTube 資料夾`, 'ok');
    } catch (error) {
        if (!/已取消/.test(error.message)) toast(error.message, 'error');
    }
});

window.ytd.onJob((update) => {
    if (update.state === 'done') {
        jobs.delete(update.id);
    } else {
        const job = jobs.get(update.id) || { id: update.id };
        Object.assign(job, update);
        if (update.state === 'failed' && /已取消/.test(update.error || '')) jobs.delete(update.id);
        else jobs.set(update.id, job);
    }
    renderJobs();
});

async function act(button, work, success) {
    const item = selected();
    if (!item) return;
    button.disabled = true;
    try {
        const result = await work(item);
        toast(success(result, item), 'ok');
        await refresh();
    } catch (error) {
        toast(error.message, 'error');
    } finally {
        renderDetail(false);
    }
}

ui.addPool.addEventListener('click', () =>
    act(ui.addPool, (item) => window.ytd.addToMediaPool(item.id), (r) =>
        r.imported ? '已加入媒體池的 YouTube 資料夾' : '這個素材已經在媒體池裡了'
    )
);

ui.addTimeline.addEventListener('click', () =>
    act(ui.addTimeline, (item) => window.ytd.addToTimeline(item.id, false), (r) =>
        r.createdTimeline ? `已建立時間軸「${r.createdTimeline}」並加入` : '已加到目前時間軸的結尾'
    )
);

ui.addAudio.addEventListener('click', () =>
    act(ui.addAudio, (item) => window.ytd.addToTimeline(item.id, true), (r) =>
        r.createdTimeline ? `已建立時間軸「${r.createdTimeline}」並加入音軌` : '已把音軌加到目前時間軸的結尾'
    )
);

ui.reveal.addEventListener('click', () => {
    const item = selected();
    if (item) window.ytd.reveal(item.id).catch((e) => toast(e.message, 'error'));
});

ui.remove.addEventListener('click', async () => {
    const item = selected();
    if (!item) return;
    try {
        stopMedia();
        await window.ytd.remove(item.id, false);
        selectedId = null;
        await refresh();
        renderDetail(true);
        toast('已從清單移除（檔案和媒體池裡的素材都還在）');
    } catch (error) {
        toast(error.message, 'error');
    }
});

$('openFolder').addEventListener('click', () => window.ytd.openFolder().catch(() => {}));

ui.chooseApp.addEventListener('click', async () => {
    try {
        await window.ytd.chooseApp();
        await refresh();
    } catch (error) {
        toast(error.message, 'error');
    }
});

// Paste a link anywhere in the panel
document.addEventListener('paste', (e) => {
    if (e.target === ui.url) return;
    const text = (e.clipboardData && e.clipboardData.getData('text')) || '';
    if (/^https?:\/\//i.test(text.trim())) {
        ui.url.value = text.trim();
        ui.url.focus();
    }
});

// The project can change while the panel is open
refresh();
setInterval(() => {
    if (!document.hidden) refresh();
}, 4000);
window.addEventListener('focus', refresh);
