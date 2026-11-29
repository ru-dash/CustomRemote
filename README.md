<img src="assets/icon.svg" width="64" height="64" alt="">

# CustomRemote

A Windows tray app for viewing and using your other PCs full screen from your main PC, games included.

Open the CustomRemote window and click one of a PC's monitors to view it.

## How it fits together

| Where | What you run | What it does |
| --- | --- | --- |
| Main PC | `CustomRemote.exe` | Lives in the tray. Shows each PC as a card, with a button per monitor, plus **Find PCs** and **Settings**. |
| Each remote PC | `host\host-setup.cmd` | One-time setup. The only thing it asks for is a password. |

The streaming is done by two open-source engines, which CustomRemote installs and controls for you: [Sunshine](https://github.com/LizardByte/Sunshine) on each remote PC and [Moonlight](https://moonlight-stream.org) on the main PC. You never need to open their windows. Both work on Windows 11 Home.

## Setup

### 1. On each remote PC

1. Copy the `host` folder to the PC, using a USB stick or a network share.
2. Run `host-setup.cmd` and accept the administrator prompt.
3. Choose a password when it asks.

### 2. On the main PC

1. Run `setup.cmd` once. It downloads portable Moonlight, builds `CustomRemote.exe`, sets the app to start when you sign in, and opens it.
2. Click **Find PCs**. Each remote PC you have set up appears with an **Add** button.
3. Click **Add** and enter the password you chose on that PC.

The first connection pairs the two PCs automatically.

### Optional: a virtual screen sized to your main PC

A real monitor is 16:9, but the space above your main PC's taskbar is a little wider, so a real monitor is shown with black bars at the sides. A virtual screen is created at exactly the size of that space.

1. Copy the `host` folder to the remote PC again. It must now contain `screen-sizes.txt`, which CustomRemote writes on the main PC.
2. Run `add-virtual-screen.cmd` on the remote PC and accept the administrator prompt.
3. That PC's card on the main PC gets a **Virtual screen** button.

While you are connected to the virtual screen, the remote PC's own monitor is turned off. It turns back on when you disconnect. If it stays blank, press Windows+P on that PC.

## Using it

- Click the tray icon (a blue monitor) to open or close the window. Right-click it to exit.
- A green dot on a PC's card means the PC is online.
- Click a monitor button to view that monitor full screen. The highlighted button is the monitor the PC is currently streaming. Switching monitors takes a few extra seconds, because the remote engine has to restart.
- **Edit** on a card renames or removes the PC, or changes its address or password.
- **Settings** has frame rate, picture size, quality, mouse mode and Start with Windows.

### Shortcuts in the remote screen

| Keys | Action |
| --- | --- |
| `Ctrl+Alt+Shift+Q` | Disconnect |
| `Ctrl+Alt+Shift+X` | Toggle full screen |
| `Ctrl+Alt+Shift+Z` | Release the mouse |

### Mouse

By default the remote screen fills its monitor down to the top of your taskbar, and your mouse can still move to your other monitors. For games that steer with the mouse, set **Settings > Mouse** to *Locked: full screen, for games*.

### Shared clipboard

While the remote screen is open, text you copy on one PC can be pasted on the other. The link is encrypted with a key derived from that PC's password. To use it, the remote PC's `host` folder must contain `CustomRemoteHost.exe` when you run `host-setup.cmd`. `build.cmd` creates that file.

### Tray icon position

Windows decides where tray icons go, so an app can't put itself next to a particular icon. CustomRemote asks Windows to show its icon on the taskbar rather than in the hidden `^` overflow. Drag it where you want it and Windows will remember the spot.

## Files

| Path | Purpose |
| --- | --- |
| `src/App.cs` | Window, tray icon, connecting, pairing, network scan |
| `src/Core.cs` | Saved settings and the Sunshine web API |
| `src/Clip.cs` | Encrypted clipboard link, used by both programs |
| `src/Host.cs` | `CustomRemoteHost.exe`, the small agent on each remote PC |
| `host/` | Setup scripts to copy to each remote PC |
| `setup.cmd` | One-time setup for the main PC |
| `build.cmd` | Rebuilds both programs with the C# compiler that ships with Windows. No SDK needed. |
| `hosts.json` | Your saved PCs and settings. The app writes it and git ignores it. |

## Limitations

This is a prototype.

- Passwords are stored as plain text in `hosts.json`. The file is excluded by `.gitignore`, but don't share it.
- Sunshine's certificate is self-signed and isn't verified, so only use CustomRemote on a network you trust.
- **Find PCs** scans only your local network. To reach PCs away from home, connect them with a VPN such as Tailscale and add them by address.
- The viewer window and its shortcuts come from Moonlight.
