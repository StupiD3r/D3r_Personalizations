# Taskbar Setup

Turns the Windows 10 taskbar into three floating, rounded panels: Start, your apps in the middle, and the tray with the clock.

- The panels take their colour from the bottom of your wallpaper and follow it when it changes, including with Windows Spotlight.
- Apps with an open window have a line under them.
- The far-right corner still shows the desktop.

Made for a horizontal taskbar on Windows 10. It won't work on Windows 11.

## Install

1. Put this folder somewhere permanent. The helpers run from it.
2. To centre your apps, download `CenterTaskbar.exe` from [mdhiggins/CenterTaskbar](https://github.com/mdhiggins/CenterTaskbar/releases/tag/1.92) and put it in a `CenterTaskbar` folder in here. Without it, your apps stay on the left.
3. Double-click **Apply taskbar look**. It also comes back when you sign in.

If the network and volume icons stay black, or your apps jump to the left after Explorer restarts, restart Explorer or run **Apply taskbar look** again.

## Undo

Double-click **Undo taskbar changes**. It stops the helpers and sets the taskbar to Windows 10's dark style with the full search box, normal size, transparency on and the default blue accent. If you had different settings before, change them back in Windows Settings.

## What it changes

- Taskbar size, search box, dark or light mode for the taskbar, transparency and accent colour, all for your account only. The accent colour also tints Windows' own highlights and the Start menu.
- Two sign-in entries, TaskbarPanels and CenterTaskbar.

## Building

`powershell -ExecutionPolicy Bypass -File TaskbarPanels\build.ps1` rebuilds TaskbarPanels with the compiler included in Windows, and restarts it.
