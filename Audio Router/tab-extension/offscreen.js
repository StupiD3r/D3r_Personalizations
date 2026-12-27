// Plays captured tabs on their chosen outputs and volumes. Audio never leaves this page.
const active = new Map(); // tabId -> { stream, context, gain, sinkId }

function stop(tabId) {
  const entry = active.get(tabId);
  if (!entry) return;
  active.delete(tabId);
  // Stopping the capture hands the sound back to the tab itself.
  entry.stream.getTracks().forEach((t) => t.stop());
  entry.context.close();
}

const tell = (message) => chrome.runtime.sendMessage({ target: 'background', ...message }).catch(() => {});

async function start(tabId, streamId, sinkId, volume) {
  const stream = await navigator.mediaDevices.getUserMedia({
    audio: { mandatory: { chromeMediaSource: 'tab', chromeMediaSourceId: streamId } },
  });
  const context = new AudioContext({ latencyHint: 'interactive' });
  const gain = context.createGain();
  gain.gain.value = volume;
  try {
    if (sinkId) await context.setSinkId(sinkId);
    context.createMediaStreamSource(stream).connect(gain).connect(context.destination);
    await context.resume();
  } catch (e) {
    stream.getTracks().forEach((t) => t.stop());
    context.close();
    throw e;
  }
  active.set(tabId, { stream, context, gain, sinkId });
  stream.getAudioTracks()[0].addEventListener('ended', () => { // the tab closed
    if (!active.has(tabId)) return;
    stop(tabId);
    tell({ type: 'ended', tabId });
  });
}

async function apply({ tabId, streamId, sinkId, volume }) {
  const entry = active.get(tabId);
  if (!entry) return start(tabId, streamId, sinkId, volume);
  if (entry.sinkId !== sinkId) {
    await entry.context.setSinkId(sinkId);
    entry.sinkId = sinkId;
  }
  // A short glide avoids clicks while the slider moves.
  entry.gain.gain.setTargetAtTime(volume, entry.context.currentTime, 0.02);
}

const handlers = {
  has: async ({ tabId }) => ({ active: active.has(tabId) }),
  count: async () => ({ count: active.size }),
  apply,
  release: async ({ tabId }) => stop(tabId),
};

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (message.target !== 'offscreen' || !handlers[message.type]) return;
  handlers[message.type](message).then(
    (result) => respond({ ok: true, ...result }),
    (e) => respond({ ok: false, error: e.message }),
  );
  return true;
});

// If an output is unplugged, move its tabs to the browser's own output instead of leaving them silent.
navigator.mediaDevices.addEventListener('devicechange', async () => {
  const devices = await navigator.mediaDevices.enumerateDevices();
  const present = new Set(devices.filter((d) => d.kind === 'audiooutput' && d.deviceId).map((d) => d.deviceId));
  if (!present.size) return; // access was withdrawn, so the list says nothing about what is connected
  for (const [tabId, entry] of [...active]) {
    if (entry.sinkId && !present.has(entry.sinkId)) tell({ type: 'set', tabId, sinkId: '' });
  }
});
