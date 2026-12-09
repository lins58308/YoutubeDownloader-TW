// Bridge between the sandboxed page and the plugin's main process.
const { contextBridge, ipcRenderer } = require('electron/renderer');

async function call(channel, ...args) {
    const result = await ipcRenderer.invoke(channel, ...args);
    if (!result || !result.ok) throw new Error((result && result.error) || '發生錯誤');
    return result.value;
}

contextBridge.exposeInMainWorld('ytd', {
    state: () => call('ytd:state'),
    fetch: (url, audioOnly) => call('ytd:fetch', url, audioOnly),
    cancel: (id) => call('ytd:cancel', id),
    addToMediaPool: (id) => call('ytd:addToMediaPool', id),
    place: (id, options) => call('ytd:place', id, options),
    append: (id, options) => call('ytd:append', id, options),
    remove: (id) => call('ytd:remove', id),
    setDuration: (id, duration) => call('ytd:setDuration', id, duration),
    prepareCut: (id, range) => call('ytd:prepareCut', id, range),
    startDrag: (id, range) => ipcRenderer.send('ytd:startDrag', id, range),
    reveal: (id) => call('ytd:reveal', id),
    openDestination: () => call('ytd:openDestination'),
    chooseDestination: () => call('ytd:chooseDestination'),
    resetDestination: () => call('ytd:resetDestination'),
    chooseApp: () => call('ytd:chooseApp'),
    readAudio: (id) => call('ytd:readAudio', id),
    onJob: (callback) => ipcRenderer.on('job', (event, job) => callback(job)),
    onCut: (callback) => ipcRenderer.on('cut', (event, update) => callback(update)),
    onDragged: (callback) => ipcRenderer.on('dragged', (event, result) => callback(result)),
});
