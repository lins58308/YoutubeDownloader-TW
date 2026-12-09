// Panel UI: link box, staged / added lists, preview with In–Out marks, placing on the
// timeline (at the playhead, at the end, or by dragging) and the media folder.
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
    staged: $('staged'),
    added: $('added'),
    stagedEmpty: $('stagedEmpty'),
    addedEmpty: $('addedEmpty'),
    placeholder: $('placeholder'),
    video: $('video'),
    audio: $('audio'),
    wave: $('wave'),
    play: $('play'),
    playIcon: $('playIcon'),
    seek: $('seek'),
    trim: $('trim'),
    time: $('time'),
    markIn: $('markIn'),
    markOut: $('markOut'),
    clearMarks: $('clearMarks'),
    rangeText: $('rangeText'),
    name: $('name'),
    meta: $('meta'),
    content: $('content'),
    track: $('track'),
    place: $('place'),
    append: $('append'),
    addPool: $('addPool'),
    drag: $('drag'),
    dragText: $('dragText'),
    reveal: $('reveal'),
    remove: $('remove'),
    foot: $('foot'),
    chooseDest: $('chooseDest'),
    resetDest: $('resetDest'),
    toast: $('toast'),
};

const PLAY = 'M8 5.5v13l10.5-6.5z';
const PAUSE = 'M7 5h3.5v14H7zM13.5 5H17v14h-3.5z';

let state = null;
let items = [];
let selectedId = null;
let downloadAudioOnly = false;
let placeAudioOnly = false;
const trackChoice = { video: '1', audio: '1' };
let renderedKey = '';
let waveform = null; // { id, peaks }
const jobs = new Map();
const marks = new Map(); // id → { in: seconds|null, out: seconds|null }
const cutStatus = new Map(); // "<id>|<start>|<end>" → { state: 'pending'|'ready'|'error', progress, error }
let cutTimer = null;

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

function formatPrecise(seconds) {
    if (!Number.isFinite(seconds) || seconds < 0) return '0:00.0';
    const m = Math.floor(seconds / 60);
    const s = (seconds - m * 60).toFixed(1).padStart(4, '0');
    return `${m}:${s}`;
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
const ICON_GRIP = 'M9 5h.01M9 12h.01M9 19h.01M15 5h.01M15 12h.01M15 19h.01';

let toastTimer = null;
function toast(message, kind) {
    ui.toast.textContent = message;
    ui.toast.className = 'toast' + (kind ? ' ' + kind : '');
    ui.toast.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => (ui.toast.hidden = true), kind === 'error' ? 6500 : 3600);
}

function selected() {
    return items.find((i) => i.id === selectedId) || null;
}

function describe(item) {
    const parts = [];
    if (item.duration) parts.push(formatTime(item.duration));
    const ext = (item.file.split('.').pop() || '').toUpperCase();
    parts.push(item.kind === 'audio' ? `${ext} 音訊` : `${ext} 影片`);
    if (item.state === 'added') parts.push(item.inMediaPool ? '在媒體池' : '不在媒體池');
    if (!item.exists) parts.push('檔案已不存在');
    return parts.join(' · ');
}

function typing(e) {
    const t = e.target;
    return t && (t.tagName === 'INPUT' && t.type === 'text' || t.tagName === 'SELECT' || t.isContentEditable);
}

// ---------------------------------------------------------------------------
// In / Out
// ---------------------------------------------------------------------------

function mediaDuration() {
    const media = activeMedia();
    if (media && Number.isFinite(media.duration) && media.duration > 0) return media.duration;
    const item = selected();
    return item && item.duration ? item.duration : 0;
}

// The marked part of the selected clip in seconds, or null for the whole clip
function currentRange() {
    const item = selected();
    if (!item) return null;
    const mark = marks.get(item.id);
    if (!mark || (mark.in == null && mark.out == null)) return null;
    const duration = mediaDuration();
    const start = mark.in != null ? mark.in : 0;
    const end = mark.out != null ? mark.out : duration;
    if (!(end - start > 0.04)) return null;
    return { start: Math.round(start * 1000) / 1000, end: Math.round(end * 1000) / 1000 };
}

function rangeKey(id, range) {
    return `${id}|${range.start.toFixed(3)}|${range.end.toFixed(3)}`;
}

function setMark(which) {
    const item = selected();
    const media = activeMedia();
    if (!item || !media || !Number.isFinite(media.currentTime)) return;
    const mark = marks.get(item.id) || { in: null, out: null };
    const t = Math.round(media.currentTime * 1000) / 1000;
    mark[which] = t;
    // Keep In before Out
    if (mark.in != null && mark.out != null && mark.out <= mark.in) {
        if (which === 'in') mark.out = null;
        else mark.in = null;
    }
    marks.set(item.id, mark);
    marksChanged();
}

function clearMarks() {
    const item = selected();
    if (!item) return;
    marks.delete(item.id);
    marksChanged();
}

function marksChanged() {
    renderTrim();
    drawWave();
    renderDrag();
    // Dragging a part needs it cut into its own file first
    clearTimeout(cutTimer);
    const item = selected();
    const range = currentRange();
    if (!item || !range) return;
    cutTimer = setTimeout(() => prepareCut(item.id, range), 450);
}

async function prepareCut(id, range) {
    const key = rangeKey(id, range);
    const status = cutStatus.get(key);
    if (status && status.state !== 'error') return;
    cutStatus.set(key, { state: 'pending', progress: 0 });
    renderDrag();
    try {
        await window.ytd.prepareCut(id, range);
        cutStatus.set(key, { state: 'ready', progress: 1 });
    } catch (error) {
        cutStatus.set(key, { state: 'error', error: error.message });
    }
    renderDrag();
}

window.ytd.onCut((update) => {
    const status = cutStatus.get(update.key);
    if (status && status.state === 'pending') {
        status.progress = update.progress;
        renderDrag();
    }
});

function renderTrim() {
    const item = selected();
    const duration = mediaDuration();
    const mark = item ? marks.get(item.id) : null;
    const has = !!item && item.exists;

    ui.markIn.disabled = !has;
    ui.markOut.disabled = !has;
    ui.clearMarks.disabled = !has || !mark;

    const range = currentRange();
    if (!range || !duration) {
        ui.trim.hidden = true;
        ui.rangeText.textContent = mark && (mark.in != null || mark.out != null) ? '入點要在出點之前' : '整段';
        return;
    }
    ui.trim.hidden = false;
    ui.trim.style.left = (range.start / duration) * 100 + '%';
    ui.trim.style.width = ((range.end - range.start) / duration) * 100 + '%';
    ui.trim.classList.toggle('has-in', mark.in != null);
    ui.trim.classList.toggle('has-out', mark.out != null);
    ui.rangeText.textContent = `${formatPrecise(range.start)} – ${formatPrecise(range.end)} · 長 ${formatPrecise(range.end - range.start)}`;
}

function renderDrag() {
    const item = selected();
    const ready = !!item && item.exists;
    let text = '拖到時間軸';
    let busy = false;
    if (ready) {
        const range = currentRange();
        if (range) {
            const status = cutStatus.get(rangeKey(item.id, range));
            if (!status || status.state === 'pending') {
                busy = true;
                const pct = status && status.progress > 0 ? ` ${Math.round(status.progress * 100)}%` : '';
                text = `片段準備中${pct}…`;
            } else if (status.state === 'error') {
                busy = true;
                text = '片段剪不出來';
                ui.drag.title = status.error || '';
            } else {
                text = '拖曳這一段到時間軸';
            }
        } else {
            text = '拖曳整段到時間軸';
        }
    }
    ui.dragText.textContent = text;
    ui.drag.classList.toggle('busy', busy);
    ui.drag.setAttribute('aria-disabled', String(!ready || busy));
    if (!busy) ui.drag.title = '拖到 Resolve 時間軸上要放的位置';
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
        showNotice(`YoutubeDownloader 版本太舊（${state.app.version || '?'}），請更新到 ${state.app.minVersion} 以上。`, { error: true, chooseApp: true });
    } else {
        showNotice('');
    }

    renderFoot();
    renderTracks();

    items = state.items;
    const key =
        (state.projectName || '') +
        '|' +
        items.map((i) => [i.id, i.exists, i.inMediaPool, i.duration, i.state, i.file].join(':')).join(',');
    if (key !== renderedKey) {
        renderedKey = key;
        const before = selected();
        if (selectedId && !before) selectedId = null;
        renderItems();
        renderDetail(false);
    }
    updateGrab();
}

function renderFoot() {
    const dest = state.destination;
    ui.resetDest.hidden = !(dest && dest.reason === 'custom');
    ui.chooseDest.disabled = !state.projectName;
    if (!dest) {
        ui.foot.textContent = '加入時存到專案的素材資料夾';
        return;
    }
    const why = {
        media: '（媒體池多數素材所在的資料夾）',
        downloads: '（媒體池沒有多數素材在同一個資料夾，改存到「下載」）',
        custom: '（你指定的位置）',
    }[dest.reason];
    ui.foot.textContent = `加入時存到：${dest.dir}${why || ''}`;
}

function renderTracks() {
    const item = selected();
    const audioOnly = placeAudioOnly || (item && item.kind === 'audio');
    const kind = audioOnly ? 'audio' : 'video';
    const letter = audioOnly ? 'A' : 'V';
    const count = (state && state.tracks && state.tracks[kind]) || 1;
    const signature = `${kind}:${count}`;
    if (ui.track.dataset.signature !== signature) {
        ui.track.dataset.signature = signature;
        ui.track.replaceChildren();
        for (let i = 1; i <= count; i++) ui.track.appendChild(new Option(letter + i, String(i)));
        ui.track.appendChild(new Option(`新軌道 ${letter}${count + 1}`, 'new'));
    }
    const wanted = trackChoice[kind];
    ui.track.value = [...ui.track.options].some((o) => o.value === wanted) ? wanted : '1';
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
// Lists
// ---------------------------------------------------------------------------

function makeRow(item) {
    const row = el('div', 'row' + (item.id === selectedId ? ' sel' : '') + (item.exists ? '' : ' missing'));
    row.dataset.id = item.id;
    row.tabIndex = 0;
    row.draggable = item.exists;

    row.appendChild(svg(ICON_GRIP, 'grip'));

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

    if (item.state === 'added' && item.inMediaPool) {
        const wrap = el('span');
        wrap.title = '在媒體池';
        wrap.appendChild(svg(ICON_CHECK, 'pool'));
        row.appendChild(wrap);
    }
    row.appendChild(
        el('span', 'tag ' + (item.state === 'staged' ? 'tmp' : item.kind === 'audio' ? 'a' : 'v'), item.state === 'staged' ? '暫存' : item.kind === 'audio' ? '音軌' : '影片')
    );

    row.addEventListener('click', () => select(item.id));
    row.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') select(item.id);
    });
    row.addEventListener('dragstart', (e) => {
        e.preventDefault();
        // The selected row carries its In–Out part; other rows the whole clip
        beginDrag(item, item.id === selectedId ? currentRange() : null);
    });
    return row;
}

function renderItems() {
    const staged = items.filter((i) => i.state === 'staged');
    const added = items.filter((i) => i.state !== 'staged');
    ui.staged.replaceChildren(...staged.map(makeRow));
    ui.added.replaceChildren(...added.map(makeRow));
    ui.stagedEmpty.hidden = staged.length > 0 || jobs.size > 0;
    ui.addedEmpty.hidden = added.length > 0;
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
    ui.stagedEmpty.hidden = items.some((i) => i.state === 'staged') || jobs.size > 0;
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
    for (const list of [ui.staged, ui.added]) {
        for (const row of list.children) row.classList.toggle('sel', row.dataset.id === id);
    }
    renderDetail(true);
}

function renderDetail(reload) {
    const item = selected();
    const has = !!item;
    const exists = has && item.exists;

    ui.name.textContent = has ? item.title : '選一個素材來預覽';
    ui.meta.textContent = has ? describe(item) : '';
    for (const b of [ui.place, ui.append, ui.addPool]) b.disabled = !exists || !state || !state.projectName;
    ui.addPool.title = has && item.state === 'added' && item.inMediaPool ? '已在媒體池' : '只匯入媒體池的 YouTube 資料夾，不放進時間軸';
    ui.reveal.disabled = !exists;
    ui.remove.disabled = !has;
    ui.remove.textContent = has && item.state === 'staged' ? '刪除暫存' : '從清單移除';

    const audioItem = has && item.kind === 'audio';
    for (const b of ui.content.children) b.disabled = audioItem;
    ui.content.classList.toggle('locked', audioItem);
    renderTracks();
    renderTrim();
    renderDrag();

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
    const duration = ui.audio.duration;
    const played = duration ? ui.audio.currentTime / duration : 0;
    const range = currentRange();
    const from = range && duration ? range.start / duration : 0;
    const to = range && duration ? range.end / duration : 1;

    if (range && duration) {
        g.fillStyle = 'rgba(126, 226, 160, 0.08)';
        g.fillRect(from * width, 0, (to - from) * width, height);
    }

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
        const a = Math.floor((i / count) * peaks.length);
        const b = Math.max(a + 1, Math.floor(((i + 1) / count) * peaks.length));
        let peak = 0;
        for (let p = a; p < b; p++) peak = Math.max(peak, peaks[p]);
        const h = Math.max(ratio, peak * (height * 0.8));
        const pos = i / count;
        const inside = pos >= from && pos <= to;
        g.fillStyle = !inside ? '#3d372c' : pos < played ? '#f0c27a' : '#6b5a3c';
        g.fillRect(i * (bar + gap), mid - h / 2, bar, h);
    }
}

function updateTransport() {
    const media = activeMedia();
    if (!media) return;
    const duration = media.duration;
    if (Number.isFinite(duration) && duration > 0) {
        ui.seek.value = Math.round((media.currentTime / duration) * 1000);
        ui.time.textContent = `${formatPrecise(media.currentTime)} / ${formatTime(duration)}`;
    }
    // Playing a marked part stops at its Out point
    const range = currentRange();
    if (range && !media.paused && media.currentTime >= range.end) {
        media.pause();
        media.currentTime = range.end;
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
        renderTrim();
        const item = selected();
        if (item && media === activeMedia() && Number.isFinite(media.duration) && !item.duration) {
            item.duration = media.duration;
            ui.meta.textContent = describe(item);
            window.ytd.setDuration(item.id, media.duration).catch(() => {});
        }
    });
    media.addEventListener('error', () => {
        if (media === activeMedia() && media.getAttribute('src')) toast('無法預覽這個檔案（仍可加入專案）。', 'error');
    });
}

function togglePlay() {
    const media = activeMedia();
    if (!media || ui.play.disabled) return;
    if (media.paused) {
        const range = currentRange();
        if (range && (media.currentTime < range.start || media.currentTime >= range.end - 0.05)) media.currentTime = range.start;
        media.play().catch(() => {});
    } else {
        media.pause();
    }
}

function nudge(seconds) {
    const media = activeMedia();
    if (!media || !Number.isFinite(media.duration)) return;
    media.currentTime = Math.min(media.duration, Math.max(0, media.currentTime + seconds));
    updateTransport();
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

// Editing keys, as in Resolve: Space, I, O, Alt+X, ← / → (Shift: 1 s)
document.addEventListener('keydown', (e) => {
    if (typing(e) || e.ctrlKey || e.metaKey) return;
    const key = e.key.toLowerCase();
    if (e.code === 'Space') {
        e.preventDefault();
        togglePlay();
    } else if (key === 'i' && !e.altKey) {
        setMark('in');
    } else if (key === 'o' && !e.altKey) {
        setMark('out');
    } else if (key === 'x' && e.altKey) {
        e.preventDefault();
        clearMarks();
    } else if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
        if (e.target === ui.seek) return;
        e.preventDefault();
        nudge((e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 1 : 1 / 30));
    }
});

ui.markIn.addEventListener('click', () => setMark('in'));
ui.markOut.addEventListener('click', () => setMark('out'));
ui.clearMarks.addEventListener('click', clearMarks);

// ---------------------------------------------------------------------------
// Downloading
// ---------------------------------------------------------------------------

function segment(container, onPick) {
    container.addEventListener('click', (e) => {
        const button = e.target.closest('button');
        if (!button || button.disabled) return;
        for (const b of container.children) {
            b.classList.toggle('on', b === button);
            b.setAttribute('aria-checked', String(b === button));
        }
        onPick(button.dataset.audio === '1');
    });
}

segment(ui.mode, (audio) => (downloadAudioOnly = audio));
segment(ui.content, (audio) => {
    placeAudioOnly = audio;
    renderTracks();
});
ui.track.addEventListener('change', () => {
    const item = selected();
    const kind = placeAudioOnly || (item && item.kind === 'audio') ? 'audio' : 'video';
    trackChoice[kind] = ui.track.value;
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
        const item = await window.ytd.fetch(url, downloadAudioOnly);
        await refresh();
        select(item.id);
        toast(`「${item.title}」已下載到暫存，加入專案時才會存進素材資料夾`, 'ok');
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

// ---------------------------------------------------------------------------
// Adding to the project
// ---------------------------------------------------------------------------

function placeOptions() {
    const item = selected();
    return {
        audioOnly: placeAudioOnly || (item && item.kind === 'audio'),
        range: currentRange(),
        track: ui.track.value,
    };
}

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

function partText(options) {
    const what = options.audioOnly ? '聲音' : '素材';
    return options.range ? `選取的${what}片段` : what;
}

ui.place.addEventListener('click', () => {
    const options = placeOptions();
    act(ui.place, (item) => window.ytd.place(item.id, options), (r) => {
        const where = `${r.createdTimeline ? `新時間軸「${r.createdTimeline}」的 ` : ''}${r.track} 軌 ${r.timecode}`;
        return `已把${partText(options)}放到 ${where}` + (r.moved ? '（原軌道那裡已有素材，改放到上方的空軌）' : '');
    });
});

ui.append.addEventListener('click', () => {
    const options = placeOptions();
    act(ui.append, (item) => window.ytd.append(item.id, options), (r) =>
        r.createdTimeline ? `已建立時間軸「${r.createdTimeline}」並加入${partText(options)}` : `已把${partText(options)}接在時間軸結尾`
    );
});

ui.addPool.addEventListener('click', () =>
    act(ui.addPool, (item) => window.ytd.addToMediaPool(item.id), (r) =>
        r.imported ? '已加入媒體池的 YouTube 資料夾' : '這個素材已經在媒體池裡了'
    )
);

// ---------------------------------------------------------------------------
// Dragging onto the timeline
// ---------------------------------------------------------------------------

function beginDrag(item, range) {
    if (!item || !item.exists) return;
    if (range) {
        const status = cutStatus.get(rangeKey(item.id, range));
        if (!status || status.state !== 'ready') {
            toast(status && status.state === 'error' ? '這一段剪不出來：' + status.error : '片段還在準備，好了再拖。', 'error');
            if (!status) prepareCut(item.id, range);
            return;
        }
    }
    window.ytd.startDrag(item.id, range);
}

ui.drag.addEventListener('dragstart', (e) => {
    e.preventDefault();
    if (ui.drag.getAttribute('aria-disabled') === 'true') return;
    beginDrag(selected(), currentRange());
});

window.ytd.onDragged(async (result) => {
    if (result.ok) {
        if (result.cut) cutStatus.clear();
        toast(`已放到時間軸，檔案存在：${result.folder}`, 'ok');
    } else if (!result.cancelled) {
        toast(result.error || '拖曳失敗', 'error');
    }
    await refresh();
});

// ---------------------------------------------------------------------------
// Files and folders
// ---------------------------------------------------------------------------

ui.reveal.addEventListener('click', () => {
    const item = selected();
    if (item) window.ytd.reveal(item.id).catch((e) => toast(e.message, 'error'));
});

ui.remove.addEventListener('click', async () => {
    const item = selected();
    if (!item) return;
    try {
        stopMedia();
        const result = await window.ytd.remove(item.id);
        marks.delete(item.id);
        selectedId = null;
        await refresh();
        renderDetail(true);
        toast(result.deleted ? '已刪除暫存檔' : '已從清單移除（檔案和媒體池裡的素材都還在）');
    } catch (error) {
        toast(error.message, 'error');
    }
});

$('openFolder').addEventListener('click', async () => {
    try {
        const result = await window.ytd.openDestination();
        if (!result.opened) toast('還沒有素材加入專案，資料夾會在第一次加入時建立。');
    } catch (error) {
        toast(error.message, 'error');
    }
});

ui.chooseDest.addEventListener('click', async () => {
    try {
        const dir = await window.ytd.chooseDestination();
        if (dir) {
            toast('之後加入的素材會存到：' + dir, 'ok');
            await refresh();
        }
    } catch (error) {
        toast(error.message, 'error');
    }
});

ui.resetDest.addEventListener('click', async () => {
    try {
        await window.ytd.resetDestination();
        await refresh();
    } catch (error) {
        toast(error.message, 'error');
    }
});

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

// The project and timeline can change while the panel is open
refresh();
setInterval(() => {
    if (!document.hidden) refresh();
}, 4000);
window.addEventListener('focus', refresh);
