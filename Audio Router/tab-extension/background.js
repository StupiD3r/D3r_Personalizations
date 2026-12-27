// Keeps each tab's output and volume. The audio itself runs in offscreen.html, which outlives this worker.
// chrome.storage.session "routes" is { tabId: { sinkId, volume, waiting } }.
// sinkId '' means the browser's own output. waiting means the browser hasn't let us take over that tab yet.

const UNCHANGED = { sinkId: '', volume: 1 };

const getRoutes = async () => (await chrome.storage.session.get('routes')).routes || {};

// One change at a time, so two quick changes can't overwrite each other's saved state.
let queue = Promise.resolve();
const inOrder = (job) => {
  const run = queue.then(job);
  queue = run.catch(() => {});
  return run;
};

async function ensureOffscreen() {
  if (await chrome.offscreen.hasDocument()) return;
  await chrome.offscreen.createDocument({
    url: 'offscreen.html',
    reasons: ['USER_MEDIA'],
    justification: 'Plays each tab on the output and at the volume you picked.',
  });
}

async function toOffscreen(message) {
  const reply = await chrome.runtime.sendMessage({ target: 'offscreen', ...message });
  if (!reply?.ok) throw new Error(reply?.error || 'The audio page did not respond.');
  return reply;
}

// The audio page takes memory, so close it once no tab is using it.
async function closeIfIdle() {
  if (!(await chrome.offscreen.hasDocument())) return;
  const { count } = await toOffscreen({ type: 'count' });
  if (count === 0) await chrome.offscreen.closeDocument();
}

function showBadge(tabId, route) {
  const text = !route ? '' : route.waiting ? '!' : '♪';
  // The tab may have closed in the meantime.
  chrome.action.setBadgeBackgroundColor({ tabId, color: '#F0B73A' }).catch(() => {});
  chrome.action.setBadgeText({ tabId, text }).catch(() => {});
}

async function save(tabId, route) {
  const routes = await getRoutes();
  if (route) routes[tabId] = route;
  else delete routes[tabId];
  await chrome.storage.session.set({ routes });
  showBadge(tabId, route);
}

// Returns null when the browser still needs a click on our icon in that tab.
async function captureId(tabId) {
  try {
    return await chrome.tabCapture.getMediaStreamId({ targetTabId: tabId });
  } catch (e) {
    if (/has not been invoked/i.test(e.message)) return null;
    throw e;
  }
}

// Changes only what the message names, so moving the volume keeps the output and the other way round.
async function set({ tabId, sinkId, volume }) {
  const { waiting, ...current } = (await getRoutes())[tabId] || UNCHANGED;
  const next = { sinkId: sinkId ?? current.sinkId, volume: volume ?? current.volume };
  if (next.sinkId === '' && next.volume === 1) {
    if (await chrome.offscreen.hasDocument()) await toOffscreen({ type: 'release', tabId });
    await save(tabId, null);
    await closeIfIdle();
    return { waiting: false };
  }
  await ensureOffscreen();
  const { active } = await toOffscreen({ type: 'has', tabId });
  // A tab can only be captured once, so an active one just gets the new settings.
  const streamId = active ? null : await captureId(tabId);
  if (!active && !streamId) {
    await save(tabId, { ...next, waiting: true });
    await closeIfIdle();
    return { waiting: true };
  }
  await toOffscreen({ type: 'apply', tabId, streamId, ...next });
  await save(tabId, { ...next, waiting: false });
  return { waiting: false };
}

async function ended({ tabId }) {
  await save(tabId, null);
  await closeIfIdle();
}

const handlers = { set, ended };

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (message.target !== 'background' || !handlers[message.type]) return;
  inOrder(() => handlers[message.type](message)).then(
    (result) => respond({ ok: true, ...result }),
    (e) => respond({ ok: false, error: e.message }),
  );
  return true;
});

// The browser clears the badge when a tab loads a new page, but the settings continue.
chrome.tabs.onUpdated.addListener(async (tabId, change) => {
  if (!change.status) return;
  const route = (await getRoutes())[tabId];
  if (route) showBadge(tabId, route);
});

chrome.tabs.onRemoved.addListener((tabId) => inOrder(async () => {
  if ((await getRoutes())[tabId]) await save(tabId, null);
}));

// Browsers keep a captured tab's "full screen" video inside the window. Make the window follow.
chrome.tabCapture.onStatusChanged.addListener((info) => inOrder(async () => {
  const { restore = {} } = await chrome.storage.session.get('restore');
  if (info.fullscreen && info.status === 'active' && !restore[info.tabId]) {
    const tab = await chrome.tabs.get(info.tabId);
    const win = await chrome.windows.get(tab.windowId);
    if (win.state === 'fullscreen') return;
    restore[info.tabId] = { windowId: win.id, state: win.state };
    await chrome.windows.update(win.id, { state: 'fullscreen' });
  } else if (!info.fullscreen && restore[info.tabId]) {
    const { windowId, state } = restore[info.tabId];
    delete restore[info.tabId];
    await chrome.windows.update(windowId, { state }).catch(() => {}); // window already closed
  }
  await chrome.storage.session.set({ restore });
}));
