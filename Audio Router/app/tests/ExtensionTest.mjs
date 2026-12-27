// Runs the real extension in a hidden Edge with a throwaway profile and two near-silent pages.
// Usage: node ExtensionTest.mjs <temp folder> [screenshot.png]. Never opens the microphone.
import { spawn } from 'node:child_process';
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const temp = process.argv[2];
const shot = process.argv[3];
const extension = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../tab-extension');
const profile = fs.mkdtempSync(path.join(temp, 'ext-test-'));
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const server = http.createServer((req, res) => {
  res.setHeader('content-type', 'text/html');
  res.end(`<title>Test page ${req.url.slice(1)}</title><script>const c=new AudioContext(),o=c.createOscillator(),g=c.createGain();g.gain.value=0.00002;o.connect(g).connect(c.destination);o.start()</script>`);
}).listen(0, '127.0.0.1');
await new Promise((r) => server.once('listening', r));
const site = `http://127.0.0.1:${server.address().port}`;

const edge = spawn('C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', [
  '--headless=new', '--remote-debugging-pipe', '--enable-unsafe-extension-debugging', '--no-first-run', '--disable-gpu',
  '--autoplay-policy=no-user-gesture-required', `--user-data-dir=${profile}`, 'about:blank',
], { stdio: ['ignore', 'ignore', 'ignore', 'pipe', 'pipe'] });

let id = 0;
let buffer = '';
const waiting = new Map();
edge.stdio[4].on('data', (d) => {
  buffer += d;
  let end;
  while ((end = buffer.indexOf('\0')) >= 0) {
    const m = JSON.parse(buffer.slice(0, end));
    buffer = buffer.slice(end + 1);
    const w = waiting.get(m.id);
    if (!w) continue;
    waiting.delete(m.id);
    if (m.error) w.reject(new Error(m.error.message)); else w.resolve(m.result);
  }
});
const cdp = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
  waiting.set(++id, { resolve, reject });
  setTimeout(() => reject(new Error(`${method} timed out`)), 8000).unref();
  edge.stdio[3].write(`${JSON.stringify({ id, method, params, sessionId })}\0`);
});
const targets = async () => (await cdp('Target.getTargets', { filter: [{}] })).targetInfos;
const attach = async (targetId) => (await cdp('Target.attachToTarget', { targetId, flatten: true })).sessionId;
const run = async (session, expression) => {
  const r = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }, session);
  if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text);
  return r.result.value;
};
const until = async (fn, ms = 5000) => {
  const end = Date.now() + ms;
  let v;
  do { v = await fn(); if (v) return v; await sleep(150); } while (Date.now() < end);
  return v;
};

let failures = 0;
const check = (name, ok, detail = '') => { if (!ok) failures++; console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail === '' ? '' : `  (${detail})`}`); };

try {
  const { id: ext } = await cdp('Extensions.loadUnpacked', { path: extension });
  const origin = `chrome-extension://${ext}`;
  await cdp('Browser.grantPermissions', { origin, permissions: ['audioCapture'] });
  const pageA = (await cdp('Target.createTarget', { url: `${site}/A` })).targetId;
  const pageB = (await cdp('Target.createTarget', { url: `${site}/B` })).targetId;
  const popup = await attach((await cdp('Target.createTarget', { url: `${origin}/popup.html` })).targetId);
  await until(() => run(popup, 'typeof rows !== "undefined" && rows.size === 2'));

  // Helpers inside the popup page, driving the same controls a person uses.
  await run(popup, `window.t = (name) => [...rows].find(([, r]) => r.title.textContent === 'Test page ' + name);
    window.pick = (name, value) => { const r = t(name)[1]; r.output.value = value; r.output.dispatchEvent(new Event('change')); };
    window.slide = (name, v) => { const r = t(name)[1]; r.volume.value = v; r.volume.dispatchEvent(new Event('input')); }; 0`);
  const routes = async () => run(popup, `(async () => { const { routes = {} } = await chrome.storage.session.get('routes'); return Object.fromEntries(['A', 'B'].map((n) => [n, routes[t(n)[0]] || null])); })()`);
  check('lists both tabs', (await run(popup, 'rows.size')) === 2);
  const outs = await run(popup, 'outputs.map((d) => ({ id: d.deviceId, label: d.label }))');
  check('sees output names', outs.length > 1, outs.map((o) => o.label).join(' | '));
  const target = outs.find((o) => /MU1000/.test(o.label)) || outs[1];
  const other = outs.find((o) => o.id !== target.id);

  await run(popup, `pick('A', ${JSON.stringify(target.id)}); slide('A', 40)`);
  await until(async () => (await routes()).A?.volume === 0.4);
  const saved = (await routes()).A;
  check('untouched tab: choice is saved and asks for a click', saved?.waiting && saved.sinkId === target.id && !(await run(popup, "$('waiting').hidden")), JSON.stringify({ ...saved, sinkId: '…' }));
  if (shot) {
    await cdp('Emulation.setDeviceMetricsOverride', { width: 460, height: 300, deviceScaleFactor: 2, mobile: false }, popup);
    await sleep(300);
    fs.writeFileSync(shot, Buffer.from((await cdp('Page.captureScreenshot', {}, popup)).data, 'base64'));
  }

  // A real click on the extension's icon, once per tab.
  const click = async (targetId) => {
    await cdp('Target.activateTarget', { targetId });
    await sleep(300);
    const tabTarget = (await targets()).find((x) => x.type === 'tab' && x.url === (targetId === pageA ? `${site}/A` : `${site}/B`));
    await cdp('Extensions.triggerAction', { id: ext, targetId: tabTarget.targetId });
  };
  await click(pageA);
  await until(async () => (await routes()).A?.waiting === false);
  check('icon click applies the saved choice', (await routes()).A?.waiting === false);

  const offscreen = await attach((await until(async () => (await targets()).find((x) => x.url === `${origin}/offscreen.html`))).targetId);
  const audio = async (name) => { const tab = await run(popup, `t('${name}')[0]`); return run(offscreen, `(() => { const e = active.get(${tab}); return e ? { sink: e.context.sinkId, gain: e.gain.gain.value, state: e.context.state } : null; })()`); };
  const a = await audio('A');
  check('tab A plays on the chosen output at 40%', a?.sink === target.id && Math.abs(a.gain - 0.4) < 0.01 && a.state === 'running', a && `gain ${a.gain.toFixed(2)}, ${a.state}`);

  // Measure the sound itself, not only the settings.
  const level = async (name) => { const tab = await run(popup, `t('${name}')[0]`); return run(offscreen, `(async () => { const e = active.get(${tab}); const m = e.context.createAnalyser(); e.gain.connect(m); await new Promise((r) => setTimeout(r, 400)); const b = new Float32Array(m.fftSize); m.getFloatTimeDomainData(b); e.gain.disconnect(m); return Math.max(...b); })()`); };
  const low = await level('A');
  await run(popup, `for (let v = 40; v <= 80; v += 2) slide('A', v)`);
  await until(async () => Math.abs((await audio('A')).gain - 0.8) < 0.01);
  const high = await level('A');
  check('dragging to 80% doubles the real sound level', low > 0 && Math.abs(high / low - 2) < 0.2, `${low.toExponential(2)} -> ${high.toExponential(2)}`);

  await click(pageB);
  await sleep(500);
  await run(popup, `pick('B', ${JSON.stringify(other.id)})`);
  await until(async () => (await audio('B'))?.sink === other.id);
  const [a2, b2] = [await audio('A'), await audio('B')];
  check('two tabs play on different outputs at once', a2?.sink === target.id && b2?.sink === other.id, `${target.label} / ${other.label}`);

  await run(popup, `pick('A', '')`);
  await until(async () => (await audio('A'))?.sink === '');
  check('Browser output keeps the volume', (await audio('A'))?.sink === '' && Math.abs((await audio('A')).gain - 0.8) < 0.01);
  await run(popup, `slide('A', 100)`);
  await until(async () => (await audio('A')) === null);
  check('full volume on browser output releases the tab', (await audio('A')) === null && (await routes()).A === null);

  const tabB = await run(popup, `t('B')[0]`);
  await cdp('Target.closeTarget', { targetId: pageB });
  const clean = await until(async () => !(await targets()).some((x) => x.url === `${origin}/offscreen.html`));
  check('closing the last changed tab cleans up and unloads the audio page', clean && !(await run(popup, `chrome.storage.session.get('routes').then((s) => ${tabB} in (s.routes || {}))`)));
} catch (e) {
  failures++;
  console.log(`FAIL  stopped early: ${e.message}`);
} finally {
  await cdp('Browser.close').catch(() => {});
  await Promise.race([new Promise((r) => edge.once('exit', r)), sleep(4000)]);
  if (edge.exitCode === null) edge.kill();
  server.close();
  await sleep(500);
  fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 });
}
console.log(failures ? `${failures} failed` : 'all passed');
process.exit(failures ? 1 : 0);
