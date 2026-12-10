// Resolve media pool / timeline access, the per-project clip list, where files are kept and
// the link to YoutubeDownloader. Used by main.js (kept apart so it can be tested on its own).
//
// Files: a download first goes to a staging folder ("暫存"). Only when it is added to the
// project (media pool, timeline or dragged onto the timeline) is it moved into the project's
// media folder: a "YouTube" folder next to the media most of the media pool's clips share,
// or Downloads\YouTube\<project> when there is no such majority. Staged files that are never
// added are deleted when the panel closes.

const { app } = require('electron');
const { spawn, execFile } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { pathToFileURL } = require('url');
const WorkflowIntegration = require('./WorkflowIntegration.node');

const PLUGIN_ID = 'com.lins58308.youtubedownloader.resolve';
const BIN_NAME = 'YouTube';
const FOLDER_NAME = 'YouTube';
const MIN_APP_VERSION = [2, 2, 0];
const MIN_APP_VERSION_TEXT = MIN_APP_VERSION.join('.');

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

function requireProject() {
    const project = getProject();
    const mediaPool = project && project.GetMediaPool();
    if (!project || !mediaPool) throw new Error('請先在 DaVinci Resolve 開啟一個專案。');
    return { project, mediaPool };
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

function walkClips(folder, visit) {
    for (const clip of folder.GetClipList() || []) {
        if (visit(clip, folder) === false) return false;
    }
    for (const sub of folder.GetSubFolderList() || []) {
        if (walkClips(sub, visit) === false) return false;
    }
    return true;
}

function findClipIn(mediaPool, filePath) {
    let found = null;
    walkClips(mediaPool.GetRootFolder(), (clip, folder) => {
        if (samePath(clip.GetClipProperty('File Path'), filePath)) {
            found = { clip, folder };
            return false;
        }
        return true;
    });
    return found;
}

function findClip(filePath) {
    const mediaPool = getMediaPool();
    return mediaPool ? findClipIn(mediaPool, filePath) : null;
}

// Every file path in the media pool, for telling which of our files are in the project
function getMediaPoolPaths() {
    const mediaPool = getMediaPool();
    const paths = new Set();
    if (!mediaPool) return paths;
    walkClips(mediaPool.GetRootFolder(), (clip) => {
        const p = clip.GetClipProperty('File Path');
        if (p) paths.add(path.resolve(p).toLowerCase());
    });
    return paths;
}

// The media pool clip for a file: the one already imported anywhere in the media pool,
// or a new one in the "YouTube" bin. The bin the user was looking at stays selected.
function ensureClip(filePath) {
    if (!fs.existsSync(filePath)) throw new Error('檔案已不存在：' + filePath);
    const { mediaPool } = requireProject();

    const existing = findClipIn(mediaPool, filePath);
    if (existing) return { clip: existing.clip, imported: false };

    const bin = getBin(mediaPool);
    const previous = mediaPool.GetCurrentFolder();
    mediaPool.SetCurrentFolder(bin);
    let items;
    try {
        items = mediaPool.ImportMedia([filePath]);
    } finally {
        if (previous) mediaPool.SetCurrentFolder(previous);
    }

    if (!items || items.length === 0 || !items[0]) throw new Error('DaVinci Resolve 無法匯入這個檔案。');
    return { clip: items[0], imported: true };
}

// A clip dropped onto the timeline lands in whatever bin is open; tidy it into "YouTube"
function moveClipToBin(filePath) {
    const mediaPool = getMediaPool();
    if (!mediaPool) return false;
    const found = findClipIn(mediaPool, filePath);
    if (!found) return false;
    const bin = getBin(mediaPool);
    if (found.folder && found.folder.GetName() === BIN_NAME) return true;
    try {
        mediaPool.MoveClips([found.clip], bin);
    } catch {
        // Leaving it where Resolve put it is fine
    }
    return true;
}

// ---------------------------------------------------------------------------
// Timeline
// ---------------------------------------------------------------------------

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

function getTimelineFps(timeline) {
    const fps = parseFloat(timeline.GetSetting('timelineFrameRate'));
    return Number.isFinite(fps) && fps > 0 ? fps : 24;
}

// "01:00:05:12" (or "01:00:05;12", drop frame) → absolute timeline frame
function timecodeToFrames(timecode, fps, dropFrame) {
    const parts = String(timecode || '').split(/[:;.]/).map((p) => parseInt(p, 10) || 0);
    while (parts.length < 4) parts.unshift(0);
    const [h, m, s, f] = parts.slice(-4);
    const nominal = Math.round(fps);
    const isDrop = (dropFrame || /;/.test(timecode)) && Math.abs(fps * 1001 - nominal * 1000) < 1;
    let frames = (h * 3600 + m * 60 + s) * nominal + f;
    if (isDrop) {
        const dropped = Math.round(nominal / 15); // 2 at 29.97, 4 at 59.94
        const minutes = h * 60 + m;
        frames -= dropped * (minutes - Math.floor(minutes / 10));
    }
    return frames;
}

function clipFps(clip) {
    const fps = parseFloat(clip.GetClipProperty('FPS'));
    return Number.isFinite(fps) && fps > 0 ? fps : null;
}

function clipHasAudio(clip) {
    const channels = parseInt(clip.GetClipProperty('Audio Ch'), 10);
    if (Number.isFinite(channels)) return channels > 0;
    return !!clip.GetClipProperty('Audio Codec');
}

function clipSeconds(clip) {
    const fps = clipFps(clip);
    const frames = parseInt(clip.GetClipProperty('Frames'), 10);
    if (fps && Number.isFinite(frames) && frames > 0) return frames / fps;
    return null;
}

// AppendClipInfo for the whole clip or the In–Out range (source frames, end exclusive)
function clipInfo(clip, options) {
    const info = { mediaPoolItem: clip };
    if (options.audioOnly) info.mediaType = 2;
    const range = options.range;
    if (range && range.end > range.start) {
        const fps = clipFps(clip) || 24;
        info.startFrame = Math.max(0, Math.round(range.start * fps));
        info.endFrame = Math.max(info.startFrame + 1, Math.round(range.end * fps));
    }
    return info;
}

function ensureTimeline(project, mediaPool) {
    let timeline = project.GetCurrentTimeline();
    let created = null;
    if (!timeline) {
        timeline = mediaPool.CreateEmptyTimeline(uniqueTimelineName(project));
        if (!timeline) throw new Error('無法建立時間軸。');
        project.SetCurrentTimeline(timeline);
        created = timeline.GetName();
    }
    return { timeline, created };
}

function isTrackFree(timeline, kind, index, from, to) {
    const count = timeline.GetTrackCount(kind) || 0;
    if (index > count) return true;
    try {
        if (timeline.GetIsTrackLocked(kind, index)) return false;
    } catch {
        // Older Resolve: no lock query
    }
    for (const item of timeline.GetItemListInTrack(kind, index) || []) {
        if (item && item.GetStart() < to && item.GetEnd() > from) return false;
    }
    return true;
}

function ensureTrack(timeline, kind, index) {
    while ((timeline.GetTrackCount(kind) || 0) < index) {
        const ok = kind === 'audio' ? timeline.AddTrack('audio', 'stereo') : timeline.AddTrack('video');
        if (!ok) throw new Error('無法在時間軸新增軌道。');
    }
}

// Puts a clip (or its In–Out part, or only its sound) at the playhead on the chosen track.
// Resolve refuses to place over other clips, so a taken spot moves up to the next free
// track (made if needed). options: { audioOnly, range: {start,end} seconds, track: n | 'new' }
function placeAtPlayhead(clip, options) {
    const { project, mediaPool } = requireProject();
    const { timeline, created } = ensureTimeline(project, mediaPool);

    const fps = getTimelineFps(timeline);
    const dropFrame = String(timeline.GetSetting('timelineDropFrameTimecode')) === '1';
    const record = timecodeToFrames(timeline.GetCurrentTimecode(), fps, dropFrame);

    const range = options.range && options.range.end > options.range.start ? options.range : null;
    const seconds = range ? range.end - range.start : clipSeconds(clip) || 1;
    const length = Math.max(1, Math.ceil(seconds * fps));

    const audioOnly = !!options.audioOnly;
    const withAudio = audioOnly || clipHasAudio(clip);
    const kind = audioOnly ? 'audio' : 'video';

    let index =
        options.track === 'new'
            ? (timeline.GetTrackCount(kind) || 0) + 1
            : Math.max(1, parseInt(options.track, 10) || 1);
    const wanted = index;
    for (; index < 100; index++) {
        const free =
            isTrackFree(timeline, kind, index, record, record + length) &&
            (audioOnly || !withAudio || isTrackFree(timeline, 'audio', index, record, record + length));
        if (free) break;
    }

    ensureTrack(timeline, kind, index);
    if (!audioOnly && withAudio) ensureTrack(timeline, 'audio', index);

    const info = clipInfo(clip, { audioOnly, range });
    info.recordFrame = record;
    info.trackIndex = index;

    const added = mediaPool.AppendToTimeline([info]);
    if (!added || added.length === 0 || !added[0]) throw new Error('無法放到時間軸（軌道可能已鎖定）。');

    return {
        createdTimeline: created,
        track: (audioOnly ? 'A' : 'V') + index,
        moved: index !== wanted,
        timecode: timeline.GetCurrentTimecode(),
    };
}

// Appends a clip (or its In–Out part, or only its sound) to the end of the timeline
function appendToTimeline(clip, options) {
    const { project, mediaPool } = requireProject();
    const info = clipInfo(clip, options);

    let createdTimeline = null;
    if (!project.GetCurrentTimeline()) {
        if (options.audioOnly) {
            createdTimeline = ensureTimeline(project, mediaPool).created;
        } else {
            const timeline = mediaPool.CreateTimelineFromClips(uniqueTimelineName(project), [info]);
            if (!timeline) throw new Error('無法建立時間軸。');
            return { createdTimeline: timeline.GetName() };
        }
    }

    const added = mediaPool.AppendToTimeline([info]);
    if (!added || added.length === 0 || !added[0]) throw new Error('無法加到時間軸（時間軸可能已鎖定）。');
    return { createdTimeline };
}

// Track choices for the panel: { video: n, audio: n, timeline: name }
function getTracks() {
    const project = getProject();
    const timeline = project && project.GetCurrentTimeline();
    if (!timeline) return { timeline: null, video: 1, audio: 1 };
    return {
        timeline: timeline.GetName(),
        video: timeline.GetTrackCount('video') || 1,
        audio: timeline.GetTrackCount('audio') || 1,
    };
}

// ---------------------------------------------------------------------------
// Where files go
// ---------------------------------------------------------------------------

function safeName(name) {
    return (name || '未命名專案').replace(/[<>:"/\\|?*\x00-\x1f]/g, '_').replace(/[. ]+$/, '').slice(0, 80) || '未命名專案';
}

function getKnownPath(name, fallback) {
    try {
        return app.getPath(name);
    } catch {
        return path.join(os.homedir(), fallback);
    }
}

// Panel data (the list) per project: <Videos>\YoutubeDownloader\Resolve\<project>
function getDataRoot() {
    return path.join(getKnownPath('videos', 'Videos'), 'YoutubeDownloader', 'Resolve');
}

function getProjectDir(projectName) {
    return path.join(getDataRoot(), safeName(projectName));
}

// The folder most of the media pool's clips sit in (strictly more than half), or null.
// Temporary folders don't count: files kept there get cleaned up.
function getMajorityFolder(excludeRoot) {
    const mediaPool = getMediaPool();
    if (!mediaPool) return null;
    const counts = new Map();
    let total = 0;
    walkClips(mediaPool.GetRootFolder(), (clip) => {
        const file = clip.GetClipProperty('File Path');
        if (!file || !path.isAbsolute(file)) return true;
        const dir = path.dirname(path.resolve(file));
        if (excludeRoot && (dir + path.sep).toLowerCase().startsWith(path.resolve(excludeRoot).toLowerCase() + path.sep)) return true;
        const key = dir.toLowerCase();
        const entry = counts.get(key) || { dir, count: 0 };
        entry.count++;
        counts.set(key, entry);
        total++;
        return true;
    });
    for (const entry of counts.values()) {
        if (entry.count * 2 > total) return entry.dir;
    }
    return null;
}

// Where added files are kept for this project: { dir, reason: 'custom' | 'media' | 'downloads' }
function getDestination(projectName, settings) {
    const custom = settings && settings.destinations && settings.destinations[projectName];
    if (custom) return { dir: custom, reason: 'custom' };

    const fallback = path.join(getKnownPath('downloads', 'Downloads'), FOLDER_NAME, safeName(projectName));
    const majority = getMajorityFolder(os.tmpdir());
    // Our own folders (…\YouTube, or the Downloads one) are used as they are
    if (majority && samePath(majority, fallback)) return { dir: fallback, reason: 'downloads' };
    if (majority) {
        const dir = path.basename(majority).toLowerCase() === FOLDER_NAME.toLowerCase() ? majority : path.join(majority, FOLDER_NAME);
        return { dir, reason: 'media' };
    }
    return { dir: fallback, reason: 'downloads' };
}

function getStagingRoot() {
    return path.join(os.tmpdir(), 'YoutubeDownloader-Resolve');
}

// Staging on the same drive as the destination, so adding is an instant move
function getStagingDir(projectName, destinationDir) {
    const temp = path.join(getStagingRoot(), safeName(projectName));
    const sameDrive = path.parse(path.resolve(destinationDir)).root.toLowerCase() === path.parse(temp).root.toLowerCase();
    if (sameDrive) return temp;

    // Hidden folder beside the destination; the temp folder if that can't be made
    const beside = path.join(path.dirname(path.resolve(destinationDir)), '.YoutubeDownloader-暫存', safeName(projectName));
    try {
        fs.mkdirSync(beside, { recursive: true });
        execFile('attrib', ['+h', path.dirname(beside)], { windowsHide: true }, () => {});
        const settings = readSettings();
        const known = Array.isArray(settings.stagingDirs) ? settings.stagingDirs : [];
        if (!known.some((d) => samePath(d, path.dirname(beside)))) {
            writeSettings({ ...settings, stagingDirs: [...known, path.dirname(beside)] });
        }
        return beside;
    } catch {
        return temp;
    }
}

function uniquePath(dir, fileName) {
    const { name, ext } = path.parse(fileName);
    let candidate = path.join(dir, fileName);
    for (let i = 2; fs.existsSync(candidate); i++) candidate = path.join(dir, `${name} (${i})${ext}`);
    return candidate;
}

// Moves a file into a folder (rename, or copy + delete across drives); returns the new path
function moveFileSync(file, dir, fileName) {
    fs.mkdirSync(dir, { recursive: true });
    const target = uniquePath(dir, fileName || path.basename(file));
    try {
        fs.renameSync(file, target);
    } catch (error) {
        if (error.code !== 'EXDEV') throw error;
        fs.copyFileSync(file, target);
        try {
            fs.unlinkSync(file);
        } catch {
            // The copy is what counts
        }
    }
    return target;
}

async function moveFile(file, dir, fileName) {
    await fs.promises.mkdir(dir, { recursive: true });
    const target = uniquePath(dir, fileName || path.basename(file));
    try {
        await fs.promises.rename(file, target);
    } catch (error) {
        if (error.code !== 'EXDEV') throw error;
        await fs.promises.copyFile(file, target);
        await fs.promises.unlink(file).catch(() => {});
    }
    return target;
}

function removeQuietly(file) {
    try {
        fs.rmSync(file, { force: true, recursive: true });
        return true;
    } catch {
        return false;
    }
}

// ---------------------------------------------------------------------------
// Library (per project): <Videos>\YoutubeDownloader\Resolve\<project>\library.json
//   item: { id, title, file, kind, sourceUrl, downloadedAt, duration, state: 'staged'|'added' }
// ---------------------------------------------------------------------------

function libraryFile(projectName) {
    return path.join(getProjectDir(projectName), 'library.json');
}

function readLibraryFile(file) {
    try {
        const data = JSON.parse(fs.readFileSync(file, 'utf8'));
        const items = Array.isArray(data.items) ? data.items : [];
        // 1.0 lists: everything there was already imported
        for (const item of items) if (!item.state) item.state = 'added';
        return items;
    } catch {
        return [];
    }
}

function readLibrary(projectName) {
    return readLibraryFile(libraryFile(projectName));
}

function writeLibraryFile(file, items) {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file + '.tmp', JSON.stringify({ version: 2, items }, null, 2), 'utf8');
    fs.renameSync(file + '.tmp', file);
}

function writeLibrary(projectName, items) {
    writeLibraryFile(libraryFile(projectName), items);
}

function updateItem(projectName, id, change) {
    const items = readLibrary(projectName);
    const item = items.find((i) => i.id === id);
    if (!item) return null;
    Object.assign(item, change);
    writeLibrary(projectName, items);
    return item;
}

function allLibraryFiles() {
    const root = getDataRoot();
    let names = [];
    try {
        names = fs.readdirSync(root);
    } catch {
        return [];
    }
    return names.map((n) => path.join(root, n, 'library.json')).filter((f) => fs.existsSync(f));
}

// Staged (never added) items of every project
function listStaged() {
    const staged = [];
    for (const file of allLibraryFiles()) {
        for (const item of readLibraryFile(file)) if (item.state === 'staged') staged.push(item);
    }
    return staged;
}

// Hidden staging folders beside media folders (remembered when made)
function listStagedDirs() {
    const settings = readSettings();
    return Array.isArray(settings.stagingDirs) ? settings.stagingDirs : [];
}

// Deletes every staged file and its list entry, and the cut cache
function purgeStaged() {
    let count = 0;
    for (const file of allLibraryFiles()) {
        const items = readLibraryFile(file);
        const keep = [];
        for (const item of items) {
            if (item.state === 'staged') {
                removeQuietly(item.file);
                count++;
            } else {
                keep.push(item);
            }
        }
        if (keep.length !== items.length) writeLibraryFile(file, keep);
    }
    // Cut files (made for dragging an In–Out part) in every staging folder
    const dirs = new Set([getStagingRoot()]);
    for (const item of listStagedDirs()) dirs.add(item);
    for (const dir of dirs) {
        let names = [];
        try {
            names = fs.readdirSync(dir);
        } catch {
            continue;
        }
        for (const name of names) removeQuietly(path.join(dir, name, '_cuts'));
    }
    return count;
}

function toView(item, poolPaths) {
    const exists = fs.existsSync(item.file);
    return {
        ...item,
        exists,
        inMediaPool: poolPaths ? poolPaths.has(path.resolve(item.file).toLowerCase()) : !!item.inMediaPool,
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

// The YoutubeDownloader to use: the one chosen in the panel, the installed app, or the copy
// that the stand-alone panel installer puts in "bin" — the first one that is new enough.
async function getAppInfo(force) {
    if (appInfoCache && !force) return appInfoCache;

    const settings = readSettings();
    const candidates = [settings.exePath, await queryRegisteredExe(), path.join(__dirname, 'bin', 'YoutubeDownloader.exe')]
        .filter(Boolean)
        .filter((p, i, all) => fs.existsSync(p) && all.findIndex((q) => samePath(p, q)) === i);

    let first = null;
    let chosen = null;
    for (const exePath of candidates) {
        const version = await readFileVersion(exePath);
        const info = { exePath, version };
        if (!first) first = info;
        if (isRecentEnough(version)) {
            chosen = info;
            break;
        }
    }

    const pick = chosen || first;
    appInfoCache = {
        exePath: pick ? pick.exePath : null,
        version: pick ? pick.version : null,
        ok: !!chosen,
        needsUpdate: !chosen && !!first,
        minVersion: MIN_APP_VERSION_TEXT,
    };
    return appInfoCache;
}

// Runs one of the app's windowless editor modes and follows its JSON-lines output
function runBridge(exePath, args, onEvent) {
    return new Promise((resolve, reject) => {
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
                else if (onEvent) onEvent(message);
            }
        });
        child.stderr.on('data', () => {});

        child.on('error', (error) => reject(error));
        child.on('close', (code) => {
            if (done && code === 0) resolve(done);
            else reject(new Error(failure || (child.killed ? '已取消' : '處理失敗（代碼 ' + code + '）')));
        });

        if (onEvent) onEvent({ type: 'started', kill: () => child.kill() });
    });
}

function runFetch(exePath, url, audioOnly, outDir, onEvent) {
    const args = ['--editor-fetch', url, '--out', outDir];
    if (audioOnly) args.push('--audio');
    return runBridge(exePath, args, onEvent);
}

function runCut(exePath, file, start, end, outFile, onEvent) {
    return runBridge(
        exePath,
        ['--editor-cut', file, '--start', start.toFixed(3), '--end', end.toFixed(3), '--out', outFile],
        onEvent
    );
}

module.exports = {
    getResolve,
    getProject,
    getProjectName,
    ensureClip,
    findClip,
    moveClipToBin,
    getMediaPoolPaths,
    placeAtPlayhead,
    appendToTimeline,
    getTracks,
    timecodeToFrames,
    getProjectDir,
    getDestination,
    getStagingDir,
    getStagingRoot,
    moveFile,
    moveFileSync,
    removeQuietly,
    readLibrary,
    writeLibrary,
    updateItem,
    listStaged,
    purgeStaged,
    toView,
    readSettings,
    writeSettings,
    getAppInfo,
    runFetch,
    runCut,
    safeName,
    cleanUp: () => WorkflowIntegration.CleanUp(),
};
