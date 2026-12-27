# Audio Router

Choose which speaker or headset each app, and each browser tab, plays on. Works on Windows 10 and 11.

## Apps

Open `Audio Router.exe`. A small panel opens in the bottom-right corner. Pick an output next to an app to move its sound; the slider is its volume.

- The panel hides when you click elsewhere, press Esc, or click the arrow at its top right. The app keeps running.
- To open it again, click **^** on the taskbar and then the yellow ring icon. Drag that icon onto the taskbar to keep it in view.
- While hidden, only the icon stays loaded (about 5 MB). The panel unloads 20 seconds after you close it, so it may take a moment to open.
- To close the app, right-click the icon and choose **Quit**.
- **Default** follows the Windows default output.
- **Rename outputs** lets you give outputs your own names, such as "Headset".
- Windows remembers your choices, even after you quit.
- Most apps switch instantly. If one says "Not switched yet", it will switch the next time it reopens its audio. To force that, change the output in the app's own sound settings, then set it back to Default.
- Some simple apps play their first sound after starting on the Windows default output before they switch.
- You can choose an output for an app that hasn't made sound yet, but keep Audio Router running until it does. Windows doesn't accept the choice before then.

## Browser tabs

Install the extension once in each browser:

1. Go to `brave://extensions` or `opera://extensions`.
2. Turn on **Developer mode**.
3. Click **Load unpacked** and choose the `tab-extension` folder.

Click the extension icon to see every open tab. Each one has an output and a volume slider. Click a tab's name to go to it.

- The first time, click **Set up outputs** and allow the microphone; browsers hide output names without it. Nothing is recorded.
- The browser needs one click on the extension icon in each tab before the extension can control it. If you change a tab before that, the choice is saved and marked "Needs a click to apply". Go to that tab and click the icon, or press **Alt+Shift+A**.
- **Browser output** follows whatever the browser itself uses.
- Choices last until you close the tab or the browser.
- After updating these files, click the reload arrow on the extension's card in `brave://extensions`.

## Building

`powershell -ExecutionPolicy Bypass -File app\build.ps1` uses the compiler included with Windows.
Add `-TestOutput <folder>` to also build the tests: `EngineTest.exe` (silent, but uses your outputs) and `RenderTest.exe`.

`node app/tests/ExtensionTest.mjs <folder>` tests the extension in a hidden Edge.
