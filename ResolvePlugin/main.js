// YoutubeDownloader 繁體中文版 — DaVinci Resolve Studio workflow integration panel.
//
// Paste a link, pick video or sound only, and the clip is downloaded by YoutubeDownloader
// (its windowless "--editor-fetch" mode: H.264 + AAC MP4 or AAC M4A, which Resolve always
// decodes) and imported into a "YouTube" bin of the current project's media pool.
// Downloaded clips are listed per project with a preview, and can be added to the media
// pool or appended to the current timeline (whole clip or sound only).

const { app, BrowserWindow, ipcMain, dialog, shell } = require('electron');
const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const {
    getResolve,
    getProjectName,
    ensureClip,
    appendToTimeline,
    getProjectDir,
    readLibrary,
    writeLibrary,
    updateItem,
    toView,
    readSettings,
    writeSettings,
    getAppInfo,
    runFetch,
    cleanUp,
} = require('./bridge');

let mainWindow = null;
const jobs = new Map();

function send(channel, payload) {
    if (mainWindow && !mainWindow.isDestroyed()) mainWindow.webContents.send(channel, payload);
}

// ---------------------------------------------------------------------------
// IPC
// ---------------------------------------------------------------------------

async function getState() {
    const projectName = getProjectName();
    const appInfo = await getAppInfo(false);
    return {
        resolveConnected: !!getResolve(),
        projectName,
        projectDir: projectName ? getProjectDir(projectName) : null,
        app: appInfo,
        items: projectName ? readLibrary(projectName).map(toView) : [],
        jobs: [...jobs.values()].map(({ kill, ...job }) => job),
    };
}

async function fetchMedia(event, url, audioOnly) {
    url = String(url || '').trim();
    if (!/^https?:\/\//i.test(url)) throw new Error('請貼上以 http:// 或 https:// 開頭的連結。');

    const projectName = getProjectName();
    if (!projectName) throw new Error('請先在 DaVinci Resolve 開啟一個專案。');

    const appInfo = await getAppInfo(true);
    if (!appInfo.exePath) throw new Error('找不到 YoutubeDownloader。請先安裝或開啟一次 YoutubeDownloader，或在下方指定程式位置。');
    if (appInfo.needsUpdate) throw new Error('YoutubeDownloader 版本太舊（' + (appInfo.version || '?') + '），請更新到 2.1.0 以上。');

    const id = crypto.randomUUID();
    const job = { id, url, audioOnly: !!audioOnly, title: null, progress: 0, kill: null };
    jobs.set(id, job);
    send('job', { id, url, audioOnly: job.audioOnly, title: null, progress: 0, state: 'running' });

    const outDir = getProjectDir(projectName);
    try {
        const file = await runFetch(appInfo.exePath, url, !!audioOnly, outDir, (message) => {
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
            inMediaPool: false,
        };

        const items = readLibrary(projectName);
        items.unshift(item);
        writeLibrary(projectName, items);

        // Straight into the project
        let importError = null;
        try {
            ensureClip(file);
            item.inMediaPool = true;
            updateItem(projectName, id, { inMediaPool: true });
        } catch (error) {
            importError = error.message;
        }

        send('job', { id, state: 'done' });
        return { item: toView(item), importError };
    } catch (error) {
        send('job', { id, state: 'failed', error: error.message, title: job.title });
        throw error;
    } finally {
        jobs.delete(id);
    }
}

function findItem(id) {
    const projectName = getProjectName();
    if (!projectName) throw new Error('請先在 DaVinci Resolve 開啟一個專案。');
    const item = readLibrary(projectName).find((i) => i.id === id);
    if (!item) throw new Error('這個項目不在目前專案的清單中。');
    return { projectName, item };
}

function addToMediaPool(event, id) {
    const { projectName, item } = findItem(id);
    const result = ensureClip(item.file);
    updateItem(projectName, id, { inMediaPool: true });
    return { imported: result.imported };
}

function addToTimeline(event, id, audioOnly) {
    const { projectName, item } = findItem(id);
    const { clip } = ensureClip(item.file);
    updateItem(projectName, id, { inMediaPool: true });
    return appendToTimeline(clip, !!audioOnly || item.kind === 'audio');
}

function removeItem(event, id, deleteFile) {
    const { projectName, item } = findItem(id);
    writeLibrary(projectName, readLibrary(projectName).filter((i) => i.id !== id));
    if (deleteFile) {
        try {
            fs.unlinkSync(item.file);
        } catch {
            // Resolve may still hold it; leaving the file is harmless
        }
    }
    return true;
}

function setDuration(event, id, duration) {
    const projectName = getProjectName();
    if (projectName && Number.isFinite(duration)) updateItem(projectName, id, { duration });
    return true;
}

function cancelJob(event, id) {
    const job = jobs.get(id);
    if (job && job.kill) job.kill();
    return !!job;
}

function revealItem(event, id) {
    const { item } = findItem(id);
    shell.showItemInFolder(item.file);
    return true;
}

function openProjectFolder() {
    const projectName = getProjectName();
    if (!projectName) return false;
    const dir = getProjectDir(projectName);
    fs.mkdirSync(dir, { recursive: true });
    shell.openPath(dir);
    return true;
}

async function chooseApp() {
    const result = await dialog.showOpenDialog(mainWindow, {
        title: '選擇 YoutubeDownloader.exe',
        filters: [{ name: 'YoutubeDownloader', extensions: ['exe'] }],
        properties: ['openFile'],
    });
    if (result.canceled || !result.filePaths[0]) return getAppInfo(false);
    writeSettings({ ...readSettings(), exePath: result.filePaths[0] });
    return getAppInfo(true);
}

// Small enough files are handed to the page for the audio waveform
function readAudio(event, id) {
    const { item } = findItem(id);
    const stat = fs.statSync(item.file);
    if (stat.size > 300 * 1024 * 1024) return null;
    return fs.readFileSync(item.file);
}

function wrap(handler) {
    return async (...args) => {
        try {
            return { ok: true, value: await handler(...args) };
        } catch (error) {
            return { ok: false, error: (error && error.message) || String(error) };
        }
    };
}

function registerHandlers() {
    ipcMain.handle('ytd:state', wrap(getState));
    ipcMain.handle('ytd:fetch', wrap(fetchMedia));
    ipcMain.handle('ytd:addToMediaPool', wrap(addToMediaPool));
    ipcMain.handle('ytd:addToTimeline', wrap(addToTimeline));
    ipcMain.handle('ytd:remove', wrap(removeItem));
    ipcMain.handle('ytd:setDuration', wrap(setDuration));
    ipcMain.handle('ytd:cancel', wrap(cancelJob));
    ipcMain.handle('ytd:reveal', wrap(revealItem));
    ipcMain.handle('ytd:openFolder', wrap(openProjectFolder));
    ipcMain.handle('ytd:chooseApp', wrap(chooseApp));
    ipcMain.handle('ytd:readAudio', wrap(readAudio));
}

function createWindow() {
    mainWindow = new BrowserWindow({
        width: 980,
        height: 640,
        minWidth: 720,
        minHeight: 460,
        useContentSize: true,
        backgroundColor: '#1c1c1e',
        title: 'YoutubeDownloader',
        autoHideMenuBar: true,
        webPreferences: {
            preload: path.join(__dirname, 'preload.js'),
        },
    });
    mainWindow.setMenu(null);
    mainWindow.on('close', () => app.quit());
    mainWindow.loadFile(path.join(__dirname, 'index.html'));
}

app.whenReady().then(() => {
    registerHandlers();
    createWindow();
});

app.on('window-all-closed', () => app.quit());

app.on('quit', () => {
    for (const job of jobs.values()) if (job.kill) job.kill();
    try {
        cleanUp();
    } catch {
        // Resolve may already be gone
    }
});
