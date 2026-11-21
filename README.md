<img src="assets/icon.svg" width="64" height="64" alt="">

# CustomRemote

View and use your other PCs full screen from your main PC, games included.

Open the CustomRemote window, click a monitor on one of your PCs, and you are looking at it.

## What you see and what runs underneath

You only deal with two things, both in this repo:

| Where | What | Job |
| --- | --- | --- |
| Main PC | `CustomRemote.exe` | The window: your PCs as cards, a button per monitor, Find PCs, settings. Lives in the tray. |
| Each remote PC | `host\host-setup.cmd` | One-time setup. Asks for a password and nothing else. |

The video streaming itself is done by two open-source engines that CustomRemote installs and drives for you:
[Sunshine](https://github.com/LizardByte/Sunshine) on the remote PCs and [Moonlight](https://moonlight-stream.org) on the main PC.
You never open their screens. Both work on Windows 11 Home.

## Setup

### Each PC you want to view

1. Copy the `host` folder to that PC (USB stick or network share).
2. Run `host-setup.cmd` and accept the administrator prompt.
3. Choose a password when asked.

### Optional: a virtual screen that fits your main PC exactly

A real monitor is 16:9, but the space above your main PC's taskbar is slightly wider, so a real monitor shows with black gaps at the sides. A virtual screen takes exactly the size of that space.

1. Copy the `host` folder to the remote PC again (it must include `screen-sizes.txt`, which CustomRemote writes on the main PC).
2. Run `add-virtual-screen.cmd` there and accept the administrator prompt.
3. On the main PC, that PC's card gets a **Virtual screen** button.

While you are connected to the virtual screen, the remote PC's own monitor is switched off; it comes back when you disconnect. If it ever stays blank, press Windows+P on that PC.

### Main PC

1. Run `setup.cmd` once. It downloads the viewer, builds `CustomRemote.exe` and opens it.
2. Click **Find PCs**. Each remote PC that has been set up appears with an **Add** button.
3. Click **Add** and type the password you chose on that PC.

Pairing happens by itself the first time you connect.

## Using it

- Click the blue monitor icon in the tray to open or close the window. Right-click it for Exit.
- Each PC is a card. A green dot means it is online.
- Each monitor on that PC is a button. Click one to view that monitor full screen. The highlighted button is the monitor the PC is currently set to.
- Switching to a different monitor takes a few extra seconds while the remote PC's engine restarts.
- In the remote screen: `Ctrl+Alt+Shift+Q` leaves, `Ctrl+Alt+Shift+X` toggles full screen, `Ctrl+Alt+Shift+Z` releases the mouse.
- The remote screen fills its monitor but stops above your own taskbar, and the mouse moves freely to your other monitors. For games that steer with the mouse, switch Settings > Mouse to "Locked: full screen, for games".
- Text you copy on one PC can be pasted on the other while the remote screen is open. This needs `host-setup.cmd` to have been run on the remote PC from a `host` folder that contains `CustomRemoteHost.exe` (`build.cmd` creates it).
- **Edit** on a card renames or removes a PC, or changes its address or password.
- **Settings** has frame rate, picture size, quality, and Start with Windows.

### Tray icon position

Windows decides where tray icons sit, so a program can't place itself next to a specific icon. CustomRemote asks Windows to show its icon on the taskbar and not in the hidden `^` overflow. Drag it to the spot you want; Windows remembers it.

## Files

| File | Purpose |
| --- | --- |
| `src\App.cs` | Window, tray icon, connect, pairing, network scan |
| `src\Core.cs` | Saved settings and the host engine's web API |
| `src\Clip.cs` | Encrypted clipboard link, shared by both programs |
| `src\Host.cs` | `CustomRemoteHost.exe`, the small agent on each remote PC |
| `build.cmd` | Rebuilds `CustomRemote.exe` with the compiler that ships with Windows |
| `hosts.json` | Your saved PCs and settings (written by the app) |

## Limits of this prototype

- Passwords are stored as plain text in `hosts.json`.
- The host engine's certificate is self-signed and is not verified, so use this on a network you trust.
- Find PCs scans your local network only. Away from home, the PCs need to be reachable over a VPN such as Tailscale and added by address.
- The viewer window and its shortcuts are Moonlight's.
