// Resolve media pool / timeline access, the per-project clip list and the link to
// YoutubeDownloader. Used by main.js (kept apart so it can be tested on its own).

const { app } = require('electron');
const { spawn, execFile } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { pathToFileURL } = require('url');
const WorkflowIntegration = require('./WorkflowIntegration.node');

const PLUGIN_ID = 'com.lins58308.youtubedownloader.resolve';
const BIN_NAME = 'YouTube';
const MIN_APP_VERSION = [2, 1, 0];

let resolveObj = null;

// ---------------------------------------------------------------------------
// Resolve
// ---------------------------------------------------------------------------

function getResolve() {
    if (!resolveObj) {
        try {
            if (!WorkflowIntegration.Initialize(PLUGIN_ID)) return null;
            resolveObj = WorkflowIntegration.GetResolve() || null;
        } catch {
            // Not started from Resolve's Workflow Integrations menu
            return null;
        }
    }
    return resolveObj;
}

function getProject() {
    const resolve = getResolve();
    if (!resolve) return null;
    const pm = resolve.GetProjectManager();
    return pm ? pm.GetCurrentProject() : null;
}

function getMediaPool() {
    const project = getProject();
    return project ? project.GetMediaPool() : null;
}

function getProjectName() {
    const project = getProject();
    return (project && project.GetName()) || null;
}

// The "YouTube" bin under the media pool root, created on first use
function getBin(mediaPool) {
    const root = mediaPool.GetRootFolder();
    if (!root) throw new Error('找不到媒體池。');
    for (const folder of root.GetSubFolderList() || []) {
        if (folder.GetName() === BIN_NAME) return folder;
    }
    const bin = mediaPool.AddSubFolder(root, BIN_NAME);
    if (!bin) throw new Error('無法在媒體池建立「YouTube」資料夾。');
    return bin;
}

function samePath(a, b) {
    return !!a && !!b && path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();
}

function findClip(folder, filePath) {
    for (const clip of folder.GetClipList() || []) {
        if (samePath(clip.GetClipProperty('File Path'), filePath)) return clip;
    }
    for (const sub of folder.GetSubFolderList() || []) {
        const found = findClip(sub, filePath);
        if (found) return found;
    }
    return null;
}

// The media pool clip for a file: the one already imported anywhere in the media pool,
// or a new one in the "YouTube" bin. The bin the user was looking at stays selected.
function ensureClip(filePath) {
    if (!fs.existsSync(filePath)) throw new Error('檔案已不存在：' + filePath);

    const mediaPool = getMediaPool();
    if (!mediaPool) throw new Error('請先在 DaVinci Resolve 開啟一個專案。');

    const existing = findClip(mediaPool.GetRootFolder(), filePath);
    if (existing) return { clip: existing, imported: false };

    const bin = getBin(mediaPool);
    const previous = mediaPool.GetCurrentFolder();
    mediaPool.SetCurrentFolder(bin);
    let items;
    try {
        items = mediaPool.ImportMedia([filePath]);
    } finally {
        if (previous) mediaPool.SetCurrentFolder(previous);
    }

    if (!items || items.length === 0) throw new Error('DaVinci Resolve 無法匯入這個檔案。');
    return { clip: items[0], imported: true };
}

// Appends a clip (or only its sound) to the current timeline, making one if there is none
function appendToTimeline(clip, audioOnly) {
    const project = getProject();
    const mediaPool = getMediaPool();
    if (!project || !mediaPool) throw new Error('請先在 DaVinci Resolve 開啟一個專案。');

    const clipInfo = audioOnly ? { mediaPoolItem: clip, mediaType: 2 } : { mediaPoolItem: clip };

    let createdTimeline = null;
    if (!project.GetCurrentTimeline()) {
        if (audioOnly) {
            const timeline = mediaPool.CreateEmptyTimeline(uniqueTimelineName(project));
            if (!timeline) throw new Error('無法建立時間軸。');
            project.SetCurrentTimeline(timeline);
            createdTimeline = timeline.GetName();
        } else {
            const timeline = mediaPool.CreateTimelineFromClips(uniqueTimelineName(project), [clipInfo]);
            if (!timeline) throw new Error('無法建立時間軸。');
            return { createdTimeline: timeline.GetName() };
        }
    }

    const added = mediaPool.AppendToTimeline([clipInfo]);
    if (!added || added.length === 0) throw new Error('無法加到時間軸（時間軸可能已鎖定）。');
    return { createdTimeline };
}

function uniqueTimelineName(project) {
    const names = new Set();
    const count = project.GetTimelineCount() || 0;
    for (let i = 1; i <= count; i++) {
        const t = project.GetTimelineByIndex(i);
        if (t) names.add(t.GetName());
    }
    let name = 'YouTube';
    for (let i = 2; names.has(name); i++) name = 'YouTube ' + i;
    return name;
}

// ---------------------------------------------------------------------------
// Library (per project): <Videos>\YoutubeDownloader\Resolve\<project>\library.json
// ---------------------------------------------------------------------------

function safeName(name) {
    return (name || '未命名專案').replace(/[<>:"/\\|?*\x00-\x1f]/g, '_').replace(/[. ]+$/, '').slice(0, 80) || '未命名專案';
}

function getVideosDir() {
    try {
        return app.getPath('videos');
    } catch {
        return path.join(os.homedir(), 'Videos');
    }
}

function getProjectDir(projectName) {
    return path.join(getVideosDir(), 'YoutubeDownloader', 'Resolve', safeName(projectName));
}

function readLibrary(projectName) {
    try {
        const data = JSON.parse(fs.readFileSync(path.join(getProjectDir(projectName), 'library.json'), 'utf8'));
        return Array.isArray(data.items) ? data.items : [];
    } catch {
        return [];
    }
}

function writeLibrary(projectName, items) {
    const dir = getProjectDir(projectName);
    fs.mkdirSync(dir, { recursive: true });
    const file = path.join(dir, 'library.json');
    fs.writeFileSync(file + '.tmp', JSON.stringify({ version: 1, items }, null, 2), 'utf8');
    fs.renameSync(file + '.tmp', file);
}

function updateItem(projectName, id, change) {
    const items = readLibrary(projectName);
    const item = items.find((i) => i.id === id);
    if (!item) return null;
    Object.assign(item, change);
    writeLibrary(projectName, items);
    return item;
}

function toView(item) {
    return {
        ...item,
        exists: fs.existsSync(item.file),
        url: pathToFileURL(item.file).href,
    };
}

// ---------------------------------------------------------------------------
// YoutubeDownloader
// ---------------------------------------------------------------------------

function settingsFile() {
    return path.join(app.getPath('userData'), 'settings.json');
}

function readSettings() {
    try {
        return JSON.parse(fs.readFileSync(settingsFile(), 'utf8'));
    } catch {
        return {};
    }
}

function writeSettings(settings) {
    fs.mkdirSync(path.dirname(settingsFile()), { recursive: true });
    fs.writeFileSync(settingsFile(), JSON.stringify(settings, null, 2), 'utf8');
}

// The app registers "ytdl-tw://" links for its Chrome extension; that entry names the exe
function queryRegisteredExe() {
    return new Promise((resolve) => {
        execFile(
            'reg',
            ['query', 'HKCU\\Software\\Classes\\ytdl-tw\\shell\\open\\command', '/ve'],
            { windowsHide: true },
            (error, stdout) => {
                if (error) return resolve(null);
                const match = /"([^"]+\.exe)"/i.exec(stdout) || /REG_SZ\s+(\S+\.exe)/i.exec(stdout);
                resolve(match ? match[1] : null);
            }
        );
    });
}

function readFileVersion(exePath) {
    return new Promise((resolve) => {
        execFile(
            'powershell.exe',
            [
                '-NoProfile',
                '-NonInteractive',
                '-Command',
                "(Get-Item -LiteralPath '" + exePath.replace(/'/g, "''") + "').VersionInfo.FileVersion",
            ],
            { windowsHide: true, timeout: 15000 },
            (error, stdout) => resolve(error ? null : String(stdout).trim() || null)
        );
    });
}

function isRecentEnough(version) {
    if (!version) return false;
    const parts = version.split('.').map((p) => parseInt(p, 10) || 0);
    for (let i = 0; i < MIN_APP_VERSION.length; i++) {
        if ((parts[i] || 0) !== MIN_APP_VERSION[i]) return (parts[i] || 0) > MIN_APP_VERSION[i];
    }
    return true;
}

let appInfoCache = null;

async function getAppInfo(force) {
    if (appInfoCache && !force) return appInfoCache;

    const settings = readSettings();
    const candidates = [settings.exePath, await queryRegisteredExe()].filter(Boolean);
    const exePath = candidates.find((p) => fs.existsSync(p)) || null;
    const version = exePath ? await readFileVersion(exePath) : null;

    appInfoCache = {
        exePath,
        version,
        ok: !!exePath && isRecentEnough(version),
        needsUpdate: !!exePath && !isRecentEnough(version),
    };
    return appInfoCache;
}

function runFetch(exePath, url, audioOnly, outDir, onEvent) {
    return new Promise((resolve, reject) => {
        const args = ['--editor-fetch', url, '--out', outDir];
        if (audioOnly) args.push('--audio');

        const child = spawn(exePath, args, { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
        let buffer = '';
        let done = null;
        let failure = null;

        child.stdout.setEncoding('utf8');
        child.stdout.on('data', (chunk) => {
            buffer += chunk;
            let index;
            while ((index = buffer.indexOf('\n')) >= 0) {
                const line = buffer.slice(0, index).trim();
                buffer = buffer.slice(index + 1);
                if (!line) continue;
                let message;
                try {
                    message = JSON.parse(line);
                } catch {
                    continue;
                }
                if (message.type === 'done') done = message.file;
                else if (message.type === 'error') failure = message.message;
                else onEvent(message);
            }
        });
        child.stderr.on('data', () => {});

        child.on('error', (error) => reject(error));
        child.on('close', (code) => {
            if (done && code === 0) resolve(done);
            else reject(new Error(failure || (child.killed ? '已取消' : '下載失敗（代碼 ' + code + '）')));
        });

        onEvent({ type: 'started', kill: () => child.kill() });
    });
}

module.exports = {
    getResolve,
    getProject,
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
    cleanUp: () => WorkflowIntegration.CleanUp(),
};
