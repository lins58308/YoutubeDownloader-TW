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
    addToMediaPool: (id) => call('ytd:addToMediaPool', id),
    addToTimeline: (id, audioOnly) => call('ytd:addToTimeline', id, audioOnly),
    remove: (id, deleteFile) => call('ytd:remove', id, deleteFile),
    setDuration: (id, duration) => call('ytd:setDuration', id, duration),
    cancel: (id) => call('ytd:cancel', id),
    reveal: (id) => call('ytd:reveal', id),
    openFolder: () => call('ytd:openFolder'),
    chooseApp: () => call('ytd:chooseApp'),
    readAudio: (id) => call('ytd:readAudio', id),
    onJob: (callback) => ipcRenderer.on('job', (event, job) => callback(job)),
});
