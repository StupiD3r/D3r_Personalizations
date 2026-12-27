const $ = (id) => document.getElementById(id);
const rows = new Map(); // tabId -> { element, title, status, output, volume, holdUntil }
let outputs = [];
let currentId;
let waitingId;

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text) node.textContent = text;
  return node;
}

function showError(text) {
  $('error').textContent = text;
  $('error').hidden = !text;
}

const canRoute = (tab) => /^https?:/.test(tab.url || '');

async function goTo(tabId) {
  const tab = await chrome.tabs.update(tabId, { active: true });
  await chrome.windows.update(tab.windowId, { focused: true });
}

// Dragging a slider makes many changes. Send one at a time, and always finish with the latest.
const pending = new Map();
async function change(tabId, settings) {
  const row = rows.get(tabId);
  row.holdUntil = Date.now() + 800;
  const busy = pending.has(tabId);
  pending.set(tabId, { ...pending.get(tabId), ...settings });
  if (busy) return;
  showError('');
  try {
    let next = pending.get(tabId);
    while (Object.keys(next).length) {
      pending.set(tabId, {});
      const reply = await chrome.runtime.sendMessage({ target: 'background', type: 'set', tabId, ...next });
      if (!reply?.ok) throw new Error(reply?.error || 'The extension did not respond.');
      if (reply.waiting) waitingId = tabId;
      next = pending.get(tabId);
    }
  } catch (e) {
    row.holdUntil = 0;
    showError(`Couldn't change that tab: ${e.message}`);
  }
  pending.delete(tabId);
  await refresh();
}

function buildRow(tab) {
  const element = el('div', 'tab');
  const icon = el('img');
  icon.alt = '';
  icon.addEventListener('error', () => { icon.style.visibility = 'hidden'; });
  icon.src = `${chrome.runtime.getURL('/_favicon/')}?pageUrl=${encodeURIComponent(tab.url)}&size=32`;
  const name = el('button', 'name');
  const title = el('span');
  const status = el('span', 'status');
  name.append(title, status);
  name.addEventListener('click', () => goTo(tab.id));

  const output = el('select');
  output.append(new Option('Browser output', ''), ...outputs.map((d) => new Option(d.label, d.deviceId)));
  output.disabled = outputs.length === 0;
  output.addEventListener('change', () => change(tab.id, { sinkId: output.value }));

  const volume = el('input');
  Object.assign(volume, { type: 'range', min: 0, max: 100 });
  volume.addEventListener('input', () => {
    paint(volume);
    change(tab.id, { volume: volume.value / 100 });
  });

  element.append(icon, name, output, volume);
  const row = { element, title, status, output, volume, name, holdUntil: 0 };
  rows.set(tab.id, row);
  return row;
}

function paint(volume) {
  volume.title = `Volume ${volume.value}%`;
  volume.style.setProperty('--level', `${volume.value}%`);
}

function updateRow(tab, route) {
  const row = rows.get(tab.id);
  const title = tab.title || tab.url;
  row.title.textContent = title;
  row.name.title = `Go to ${title}`;
  row.output.setAttribute('aria-label', `Output for ${title}`);
  row.volume.setAttribute('aria-label', `Volume for ${title}`);
  row.status.textContent = route?.waiting ? 'Needs a click to apply'
    : tab.mutedInfo?.muted ? 'Muted in the browser' : tab.audible ? 'Playing' : '';
  row.status.classList.toggle('attention', Boolean(route?.waiting));
  if (Date.now() < row.holdUntil) return; // you are still changing this one
  row.output.value = route?.sinkId ?? '';
  row.volume.value = Math.round((route?.volume ?? 1) * 100);
  paint(row.volume);
}

function section(title, tabs) {
  if (!tabs.length) return [];
  return [el('h2', '', title), ...tabs.map((t) => rows.get(t.id).element)];
}

// Rows are sorted when the popup opens and then stay put, so nothing moves under your mouse.
let layout;
async function refresh() {
  const [{ routes = {} }, all] = await Promise.all([chrome.storage.session.get('routes'), chrome.tabs.query({})]);
  const tabs = all.filter(canRoute);
  for (const tab of tabs) {
    if (!rows.has(tab.id)) buildRow(tab);
    updateRow(tab, routes[tab.id]);
  }
  const ids = tabs.map((t) => t.id).sort().join();
  if (ids !== layout) {
    layout = ids;
    const current = tabs.filter((t) => t.id === currentId);
    const rest = tabs.filter((t) => t.id !== currentId);
    const busy = (t) => t.audible || routes[t.id];
    $('tabs').replaceChildren(
      ...section('This tab', current),
      ...section('Playing or changed', rest.filter(busy)),
      ...section('Other tabs', rest.filter((t) => !busy(t))),
    );
    if (!tabs.length) $('tabs').append(el('p', 'empty', 'No website tabs are open.'));
  }

  const waiting = tabs.find((t) => t.id === waitingId && routes[t.id]?.waiting);
  $('waiting').hidden = !waiting;
  if (waiting) {
    $('waiting-text').textContent = `Saved for “${waiting.title}”. To apply it, go to that tab and click this extension's icon once. Your browser requires this for each tab.`;
  }
}

$('open-setup').addEventListener('click', () => chrome.tabs.create({ url: 'setup.html' }));
$('go').addEventListener('click', () => goTo(waitingId));

(async () => {
  const [current] = await chrome.tabs.query({ active: true, currentWindow: true });
  currentId = current?.id;
  const devices = await navigator.mediaDevices.enumerateDevices();
  // "default" and "communications" are aliases of real outputs that are already in the list.
  outputs = devices.filter((d) => d.kind === 'audiooutput' && d.label && !['default', 'communications'].includes(d.deviceId));
  $('setup').hidden = outputs.length > 0;
  await refresh();

  // Opening this popup is the click the browser wanted, so apply what was saved for this tab.
  const { routes = {} } = await chrome.storage.session.get('routes');
  if (routes[currentId]?.waiting && rows.has(currentId)) await change(currentId, { sinkId: routes[currentId].sinkId });

  chrome.tabs.onUpdated.addListener(refresh);
  chrome.tabs.onRemoved.addListener(refresh);
  chrome.storage.onChanged.addListener(refresh);
})();
