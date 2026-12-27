document.getElementById('allow').addEventListener('click', async () => {
  const result = document.getElementById('result');
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    stream.getTracks().forEach((t) => t.stop());
    result.textContent = 'Done. Go to the tab you want to move and click the extension icon.';
  } catch (e) {
    result.textContent = e.name === 'NotFoundError'
      ? 'No microphone was found. Connect one, such as your headset, then try again.'
      : "Access wasn't allowed. Click the icon at the left of the address bar, allow the microphone, then try again.";
  }
});
