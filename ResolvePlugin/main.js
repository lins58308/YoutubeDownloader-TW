// YoutubeDownloader 繁體中文版 — DaVinci Resolve Studio workflow integration panel.
//
// Paste a link, pick video or sound only, and the clip is downloaded by YoutubeDownloader
// (its windowless "--editor-fetch" mode: H.264 + AAC MP4 or AAC M4A, which Resolve always
// decodes) into a staging folder. Preview it, mark In / Out to use only a part, then put it
// at the playhead on a chosen track, append it, add it to the media pool only, or drag it
// straight onto the timeline. Only then is the file moved into the project's media folder
// and imported into the "YouTube" bin. Staged clips never added are deleted on close.

const { app, BrowserWindow, ipcMain, dialog, shell, nativeImage } = require('electron');
const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const bridge = require('./bridge');

let mainWindow = null;
let closeConfirmed = false;
const jobs = new Map();
const cuts = new Map(); // "<id>|<start>|<end>" → { file, promise, kill }

function send(channel, payload) {
    if (mainWindow && !mainWindow.isDestroyed()) mainWindow.webContents.send(channel, payload);
}

function requireProjectName() {
    const projectName = bridge.getProjectName();
    if (!projectName) throw new Error('請先在 DaVinci Resolve 開啟一個專案。');
    return projectName;
}

function findItem(id) {
    const projectName = requireProjectName();
    const item = bridge.readLibrary(projectName).find((i) => i.id === id);
    if (!item) throw new Error('這個項目不在目前專案的清單中。');
    return { projectName, item };
}

function formatRange(seconds) {
    const m = Math.floor(seconds / 60);
    const s = Math.floor(seconds % 60);
    return `${m}m${String(s).padStart(2, '0')}s`;
}

function cutFileName(item, range) {
    const { name, ext } = path.parse(item.file);
    return `${name} (${formatRange(range.start)}-${formatRange(range.end)})${ext}`;
}

function validRange(range) {
    return range && Number.isFinite(range.start) && Number.isFinite(range.end) && range.end - range.start > 0.04 ? range : null;
}

// ---------------------------------------------------------------------------
// State
// ---------------------------------------------------------------------------

// Resolve's scripting calls are synchronous. While Windows runs a drag (Electron keeps
// handling timers and IPC inside that loop) Resolve is busy reading the dropped file from
// this process; calling into Resolve then deadlocks both sides and the panel freezes.
// So nothing talks to Resolve during a drag and for a moment after it.
let dragging = false;
let resolveQuietUntil = 0;
let lastState = null;

function resolveBusy() {
    return dragging || Date.now() < resolveQuietUntil;
}

const BUSY_MESSAGE = '正在拖曳到時間軸，請稍候再試。';

async function getState() {
    if (resolveBusy() && lastState) {
        return { ...lastState, busy: true, jobs: [...jobs.values()].map(({ kill, ...job }) => job) };
    }
    lastState = await readState();
    return lastState;
}

async function readState() {
    const projectName = bridge.getProjectName();
    const appInfo = await bridge.getAppInfo(false);
    const settings = bridge.readSettings();
    const poolPaths = projectName ? bridge.getMediaPoolPaths() : null;
    return {
        resolveConnected: !!bridge.getResolve(),
        projectName,
        destination: projectName ? bridge.getDestination(projectName, settings) : null,
        tracks: projectName ? bridge.getTracks() : null,
        app: appInfo,
        items: projectName ? bridge.readLibrary(projectName).map((i) => bridge.toView(i, poolPaths)) : [],
        jobs: [...jobs.values()].map(({ kill, ...job }) => job),
    };
}

// ---------------------------------------------------------------------------
// Downloading (into staging)
// ---------------------------------------------------------------------------

async function fetchMedia(event, url, audioOnly) {
    url = String(url || '').trim();
    if (!/^https?:\/\//i.test(url)) throw new Error('請貼上以 http:// 或 https:// 開頭的連結。');

    const projectName = requireProjectName();
    const appInfo = await bridge.getAppInfo(true);
    if (!appInfo.exePath) throw new Error('找不到 YoutubeDownloader。請先安裝或開啟一次 YoutubeDownloader，或在上方指定程式位置。');
    if (!appInfo.ok) throw new Error(`YoutubeDownloader 版本太舊（${appInfo.version || '?'}），請更新到 ${appInfo.minVersion} 以上。`);

    const id = crypto.randomUUID();
    const job = { id, url, audioOnly: !!audioOnly, title: null, progress: 0, kill: null };
    jobs.set(id, job);
    send('job', { id, url, audioOnly: job.audioOnly, title: null, progress: 0, state: 'running' });

    const destination = bridge.getDestination(projectName, bridge.readSettings());
    const stagingDir = bridge.getStagingDir(projectName, destination.dir);
    try {
        const file = await bridge.runFetch(appInfo.exePath, url, !!audioOnly, stagingDir, (message) => {
            if (message.type === 'started') job.kill = message.kill;
            if (message.type === 'title') job.title = message.value;
            if (message.type === 'progress') job.progress = message.value;
            send('job', { id, url, audioOnly: job.audioOnly, title: job.title, progress: job.progress, state: 'running' });
        });

        const item = {
            id,
            title: job.title || path.parse(file).name,
            file,
            kind: audioOnly ? 'audio' : 'video',
            sourceUrl: url,
            downloadedAt: new Date().toISOString(),
            duration: null,
            state: 'staged',
        };

        // The panel may have closed meanwhile (and staging been cleaned)
        if (closeConfirmed) {
            bridge.removeQuietly(file);
            throw new Error('已取消');
        }

        const items = bridge.readLibrary(projectName);
        items.unshift(item);
        bridge.writeLibrary(projectName, items);

        send('job', { id, state: 'done' });
        return bridge.toView(item);
    } catch (error) {
        send('job', { id, state: 'failed', error: error.message, title: job.title });
        throw error;
    } finally {
        jobs.delete(id);
    }
}

function cancelJob(event, id) {
    const job = jobs.get(id);
    if (job && job.kill) job.kill();
    return !!job;
}

// ---------------------------------------------------------------------------
// Adding to the project
// ---------------------------------------------------------------------------

// A staged clip moves into the project's media folder the moment it is added
async function finalize(projectName, item) {
    if (item.state !== 'staged') return item;
    if (!fs.existsSync(item.file)) throw new Error('暫存檔已不存在：' + item.file);
    const destination = bridge.getDestination(projectName, bridge.readSettings());
    const file = await bridge.moveFile(item.file, destination.dir);
    return bridge.updateItem(projectName, item.id, { file, state: 'added' });
}

async function addToMediaPool(event, id) {
    const found = findItem(id);
    const item = await finalize(found.projectName, found.item);
    const result = bridge.ensureClip(item.file);
    return { imported: result.imported, folder: path.dirname(item.file) };
}

async function placeAtPlayhead(event, id, options) {
    const found = findItem(id);
    const item = await finalize(found.projectName, found.item);
    const { clip } = bridge.ensureClip(item.file);
    return bridge.placeAtPlayhead(clip, {
        audioOnly: !!options.audioOnly || item.kind === 'audio',
        range: validRange(options.range),
        track: options.track,
    });
}

async function appendToEnd(event, id, options) {
    const found = findItem(id);
    const item = await finalize(found.projectName, found.item);
    const { clip } = bridge.ensureClip(item.file);
    return bridge.appendToTimeline(clip, {
        audioOnly: !!options.audioOnly || item.kind === 'audio',
        range: validRange(options.range),
    });
}

// Staged: the file goes too. Added: only the list entry (the project still uses the file).
function removeItem(event, id) {
    const { projectName, item } = findItem(id);
    bridge.writeLibrary(projectName, bridge.readLibrary(projectName).filter((i) => i.id !== id));
    if (item.state === 'staged') bridge.removeQuietly(item.file);
    return { deleted: item.state === 'staged' };
}

function setDuration(event, id, duration) {
    if (resolveBusy()) return false;
    const projectName = bridge.getProjectName();
    if (projectName && Number.isFinite(duration)) bridge.updateItem(projectName, id, { duration });
    return true;
}

// ---------------------------------------------------------------------------
// In / Out → a cut file for dragging
// ---------------------------------------------------------------------------

function cutsDir(projectName) {
    const destination = bridge.getDestination(projectName, bridge.readSettings());
    return path.join(bridge.getStagingDir(projectName, destination.dir), '_cuts');
}

async function prepareCut(event, id, range) {
    range = validRange(range);
    if (!range) throw new Error('入點要在出點之前。');
    const { projectName, item } = findItem(id);
    const key = `${id}|${range.start.toFixed(3)}|${range.end.toFixed(3)}`;

    const cached = cuts.get(key);
    if (cached) {
        if (cached.file && fs.existsSync(cached.file)) return { file: cached.file };
        if (cached.promise) return cached.promise;
    }

    // Only the newest range of a clip is worth finishing
    for (const [otherKey, other] of cuts) {
        if (otherKey.startsWith(id + '|') && other.kill && !other.file) other.kill();
    }

    const appInfo = await bridge.getAppInfo(false);
    if (!appInfo.ok) throw new Error(`需要 YoutubeDownloader ${appInfo.minVersion} 以上才能剪出片段。`);

    const dir = cutsDir(projectName);
    fs.mkdirSync(dir, { recursive: true });
    const out = path.join(dir, `${id}-${Math.round(range.start * 1000)}-${Math.round(range.end * 1000)}${path.extname(item.file)}`);

    const entry = { file: null, promise: null, kill: null };
    entry.promise = bridge
        .runCut(appInfo.exePath, item.file, range.start, range.end, out, (message) => {
            if (message.type === 'started') entry.kill = message.kill;
            if (message.type === 'progress') send('cut', { id, key, progress: message.value });
        })
        .then((file) => {
            entry.file = file;
            entry.kill = null;
            return { file };
        })
        .catch((error) => {
            cuts.delete(key);
            throw error;
        });
    cuts.set(key, entry);
    return entry.promise;
}

// ---------------------------------------------------------------------------
// Dragging onto the timeline
// ---------------------------------------------------------------------------

let dragIcon = null;
function getDragIcon() {
    if (!dragIcon) {
        dragIcon = nativeImage.createFromPath(path.join(__dirname, 'img', 'drag.png'));
        if (dragIcon.isEmpty()) dragIcon = nativeImage.createFromDataURL('data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAHElEQVR4nGNgGAWjYBSMglEwCkbBKBgFo2BoAgAEEAAB2XqIQQAAAABJRU5ErkJggg==');
    }
    return dragIcon;
}

// Called the moment a drag starts: the file is put where the project keeps its media (Resolve
// imports the dropped file from there), then Windows drags it. Afterwards the media pool shows
// whether it was dropped; if not, the file goes back to staging.
function startDrag(event, id, range) {
    if (resolveBusy()) return;
    let projectName;
    let item;
    try {
        ({ projectName, item } = findItem(id));
    } catch (error) {
        send('dragged', { id, ok: false, error: error.message });
        return;
    }
    range = validRange(range);

    let source = item.file;
    let cutKey = null;
    if (range) {
        cutKey = `${id}|${range.start.toFixed(3)}|${range.end.toFixed(3)}`;
        const cut = cuts.get(cutKey);
        if (!cut || !cut.file || !fs.existsSync(cut.file)) {
            send('dragged', { id, ok: false, error: '片段還在準備，請稍候再拖。' });
            return;
        }
        source = cut.file;
    }
    if (!fs.existsSync(source)) {
        send('dragged', { id, ok: false, error: '檔案已不存在：' + source });
        return;
    }

    const destination = bridge.getDestination(projectName, bridge.readSettings());
    const needsMove = !!range || item.state === 'staged';
    let target = source;
    try {
        if (needsMove) target = bridge.moveFileSync(source, destination.dir, range ? cutFileName(item, range) : undefined);
    } catch (error) {
        send('dragged', { id, ok: false, error: '無法把檔案移到專案資料夾：' + error.message });
        return;
    }

    // On Windows this returns when the drop is done (or cancelled)
    const dragStarted = Date.now();
    dragging = true;
    try {
        event.sender.startDrag({ file: target, icon: getDragIcon() });
    } catch (error) {
        if (needsMove) bridge.moveFileSync(target, path.dirname(source), path.basename(source));
        send('dragged', { id, ok: false, error: error.message });
        return;
    } finally {
        dragging = false;
        // Give Resolve time to finish importing; longer if the drag did not block
        resolveQuietUntil = Date.now() + (Date.now() - dragStarted < 300 ? 6000 : 2500);
    }

    const started = Date.now();
    const check = () => {
        if (resolveBusy()) {
            setTimeout(check, 500);
            return;
        }
        let found = false;
        try {
            found = !!bridge.findClip(target);
        } catch {
            found = false;
        }

        if (found) {
            bridge.moveClipToBin(target);
            if (range) {
                if (cutKey) cuts.delete(cutKey);
                const items = bridge.readLibrary(projectName);
                const at = items.findIndex((i) => i.id === id);
                items.splice(at + 1, 0, {
                    id: crypto.randomUUID(),
                    title: `${item.title}（${formatClock(range.start)}–${formatClock(range.end)}）`,
                    file: target,
                    kind: item.kind,
                    sourceUrl: item.sourceUrl,
                    downloadedAt: new Date().toISOString(),
                    duration: range.end - range.start,
                    state: 'added',
                    cutOf: id,
                });
                bridge.writeLibrary(projectName, items);
            } else if (item.state === 'staged') {
                bridge.updateItem(projectName, id, { file: target, state: 'added' });
            }
            send('dragged', { id, ok: true, cut: !!range, folder: path.dirname(target) });
            return;
        }

        if (Date.now() - started < 14000) {
            setTimeout(check, 900);
            return;
        }

        // Not dropped on Resolve: put it back
        if (needsMove) {
            try {
                const back = bridge.moveFileSync(target, path.dirname(source), path.basename(source));
                if (range && cutKey && cuts.get(cutKey)) cuts.get(cutKey).file = back;
            } catch {
                // Leave it; it is still listed
            }
        }
        send('dragged', { id, ok: false, cancelled: true });
    };
    setTimeout(check, 300);
}

function formatClock(seconds) {
    const m = Math.floor(seconds / 60);
    const s = (seconds % 60).toFixed(1).padStart(4, '0');
    return `${m}:${s}`;
}

// ---------------------------------------------------------------------------
// Folders and the app
// ---------------------------------------------------------------------------

function revealItem(event, id) {
    const { item } = findItem(id);
    shell.showItemInFolder(item.file);
    return true;
}

function openDestination() {
    const projectName = requireProjectName();
    const { dir } = bridge.getDestination(projectName, bridge.readSettings());
    if (!fs.existsSync(dir)) return { opened: false, dir };
    shell.openPath(dir);
    return { opened: true, dir };
}

async function chooseDestination() {
    const projectName = requireProjectName();
    const result = await dialog.showOpenDialog(mainWindow, {
        title: '加入專案的素材要存到哪裡',
        properties: ['openDirectory', 'createDirectory'],
    });
    if (result.canceled || !result.filePaths[0]) return null;
    const settings = bridge.readSettings();
    settings.destinations = { ...(settings.destinations || {}), [projectName]: result.filePaths[0] };
    bridge.writeSettings(settings);
    return result.filePaths[0];
}

function resetDestination() {
    const projectName = requireProjectName();
    const settings = bridge.readSettings();
    if (settings.destinations) delete settings.destinations[projectName];
    bridge.writeSettings(settings);
    return true;
}

async function chooseApp() {
    const result = await dialog.showOpenDialog(mainWindow, {
        title: '選擇 YoutubeDownloader.exe',
        filters: [{ name: 'YoutubeDownloader', extensions: ['exe'] }],
        properties: ['openFile'],
    });
    if (result.canceled || !result.filePaths[0]) return bridge.getAppInfo(false);
    bridge.writeSettings({ ...bridge.readSettings(), exePath: result.filePaths[0] });
    return bridge.getAppInfo(true);
}

// Small enough files are handed to the page for the audio waveform
function readAudio(event, id) {
    const { item } = findItem(id);
    const stat = fs.statSync(item.file);
    if (stat.size > 300 * 1024 * 1024) return null;
    return fs.readFileSync(item.file);
}

// ---------------------------------------------------------------------------
// Wiring
// ---------------------------------------------------------------------------

function wrap(handler, options = {}) {
    return async (...args) => {
        if (options.touchesResolve && resolveBusy()) return { ok: false, error: BUSY_MESSAGE };
        try {
            return { ok: true, value: await handler(...args) };
        } catch (error) {
            return { ok: false, error: (error && error.message) || String(error) };
        }
    };
}

function registerHandlers() {
    ipcMain.handle('ytd:state', wrap(getState));
    ipcMain.handle('ytd:fetch', wrap(fetchMedia, { touchesResolve: true }));
    ipcMain.handle('ytd:cancel', wrap(cancelJob));
    ipcMain.handle('ytd:addToMediaPool', wrap(addToMediaPool, { touchesResolve: true }));
    ipcMain.handle('ytd:place', wrap(placeAtPlayhead, { touchesResolve: true }));
    ipcMain.handle('ytd:append', wrap(appendToEnd, { touchesResolve: true }));
    ipcMain.handle('ytd:remove', wrap(removeItem, { touchesResolve: true }));
    ipcMain.handle('ytd:setDuration', wrap(setDuration));
    ipcMain.handle('ytd:prepareCut', wrap(prepareCut, { touchesResolve: true }));
    ipcMain.handle('ytd:reveal', wrap(revealItem, { touchesResolve: true }));
    ipcMain.handle('ytd:openDestination', wrap(openDestination, { touchesResolve: true }));
    ipcMain.handle('ytd:chooseDestination', wrap(chooseDestination, { touchesResolve: true }));
    ipcMain.handle('ytd:resetDestination', wrap(resetDestination, { touchesResolve: true }));
    ipcMain.handle('ytd:chooseApp', wrap(chooseApp));
    ipcMain.handle('ytd:readAudio', wrap(readAudio, { touchesResolve: true }));
    ipcMain.on('ytd:startDrag', startDrag);
}

function cleanUpStaging() {
    for (const job of jobs.values()) if (job.kill) job.kill();
    for (const cut of cuts.values()) {
        if (cut.kill) cut.kill();
        if (cut.file) bridge.removeQuietly(cut.file);
    }
    cuts.clear();
    return bridge.purgeStaged();
}

// Staged clips that were never added are deleted on close (after asking)
function confirmClose(event) {
    if (closeConfirmed) return;
    let staged = [];
    try {
        staged = bridge.listStaged();
    } catch {
        staged = [];
    }
    const running = jobs.size;

    if (staged.length > 0 || running > 0) {
        event.preventDefault();
        const lines = [];
        if (staged.length) lines.push(`${staged.length} 個暫存素材還沒加入專案，關閉後會刪除。`);
        if (running) lines.push(`${running} 個下載會取消。`);
        const choice = dialog.showMessageBoxSync(mainWindow, {
            type: 'question',
            title: 'YoutubeDownloader',
            message: '關閉面板？',
            detail: lines.join('\n') + '\n要保留的話，先按「只加入媒體池」或把它放到時間軸。',
            buttons: ['刪除並關閉', '取消'],
            defaultId: 1,
            cancelId: 1,
            noLink: true,
        });
        if (choice !== 0) return;
    }

    closeConfirmed = true;
    cleanUpStaging();
    if (event.defaultPrevented) setImmediate(() => mainWindow && !mainWindow.isDestroyed() && mainWindow.close());
}

function createWindow() {
    mainWindow = new BrowserWindow({
        width: 1040,
        height: 680,
        minWidth: 760,
        minHeight: 500,
        useContentSize: true,
        backgroundColor: '#1c1c1e',
        title: 'YoutubeDownloader',
        autoHideMenuBar: true,
        webPreferences: {
            preload: path.join(__dirname, 'preload.js'),
        },
    });
    mainWindow.setMenu(null);
    mainWindow.on('close', confirmClose);
    mainWindow.on('closed', () => app.quit());
    mainWindow.loadFile(path.join(__dirname, 'index.html'));
}

app.whenReady().then(() => {
    // Left over from a panel that did not close normally
    try {
        bridge.purgeStaged();
    } catch {
        // Nothing to clean
    }
    registerHandlers();
    createWindow();
});

app.on('window-all-closed', () => app.quit());

app.on('quit', () => {
    for (const job of jobs.values()) if (job.kill) job.kill();
    try {
        bridge.cleanUp();
    } catch {
        // Resolve may already be gone
    }
});
