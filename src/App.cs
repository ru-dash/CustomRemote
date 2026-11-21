// CustomRemote - the window, the tray icon, and the connect logic.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace CustomRemote
{
    class Found
    {
        public string Name, Address;
    }

    // ------------------------------------------------- connect / pair / scan

    static class Remote
    {
        public const string DefaultUser = "customremote";

        public static string FindMoonlight(Settings s)
        {
            List<string> tries = new List<string>();
            if (s.Moonlight.Length > 0) tries.Add(s.Moonlight);
            tries.Add(Path.Combine(Config.Dir, @"moonlight\Moonlight.exe"));
            tries.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Moonlight Game Streaming\Moonlight.exe"));
            foreach (string p in tries) if (File.Exists(p)) return p;
            try
            {
                string dir = Path.Combine(Config.Dir, "moonlight");
                if (Directory.Exists(dir))
                    foreach (string p in Directory.GetFiles(dir, "Moonlight.exe", SearchOption.AllDirectories)) return p;
            }
            catch { }
            return null;
        }

        public static void Refresh(RemoteHost h)
        {
            h.Online = Sunshine.PortOpen(h.Address, h.Port, 800);
            if (!h.Online || !h.HasApi) return;
            if (h.Monitors != null && (DateTime.UtcNow - h.MonitorsAt).TotalMinutes < 5) return;
            try
            {
                h.CurrentOutput = Json.Str(Sunshine.GetConfig(h), "output_name", "");
                List<RemoteMonitor> mons = Sunshine.ParseDisplays(Sunshine.Http(h, "GET", "/api/logs", null, 8000));
                if (mons == null) { h.ApiError = "monitor list not available yet"; return; }
                h.Monitors = mons;
                h.MonitorsAt = DateTime.UtcNow;
                h.ApiError = null;
            }
            catch (Exception ex) { h.ApiError = Sunshine.Explain(ex); }
        }

        // output: null = leave the remote's monitor alone, "" = its primary, else a device id.
        // work / bounds: the usable area and full area of the local monitor the remote screen
        // will be shown on.
        public static Process Connect(RemoteHost h, string output, Settings s, SD.Rectangle work, SD.Rectangle bounds, Action<string> status)
        {
            string moonlight = FindMoonlight(s);
            if (moonlight == null) throw new Exception("The viewer is missing. Run setup.cmd again.");

            // A virtual screen on the remote PC can take any size, so ask for exactly the
            // space we will show it in. A real monitor keeps its own shape.
            bool virt = false;
            string target = output ?? h.CurrentOutput;
            List<RemoteMonitor> mons = h.Monitors;
            if (mons != null) foreach (RemoteMonitor m in mons) if (m.Id == target && m.Virtual) virt = true;

            if (h.HasApi)
            {
                if (!h.Paired) { status("Pairing..."); EnsurePaired(h, moonlight); }
                Dictionary<string, string> want = new Dictionary<string, string>();
                want["fec_percentage"] = s.Wifi ? "50" : "";
                if (output != null)
                {
                    want["output_name"] = output;
                    // For a virtual screen: switch it on and make it the remote PC's only
                    // screen for the session, at the size we request. Reverts afterwards.
                    want["dd_configuration_option"] = virt ? "ensure_only_display" : "";
                }
                ConfigureHost(h, want, status);
            }
            status("Starting...");
            SD.Size size = (virt && s.FreeMouse) ? work.Size : bounds.Size;
            string res = s.Resolution.Length > 0 ? s.Resolution : (size.Width & ~1) + "x" + (size.Height & ~1);
            string args = "stream " + Quote(h.StreamAddress) + " " + Quote(h.App) +
                " --resolution " + res + " --fps " + s.Fps;
            if (virt) args += " --game-optimization";   // lets the remote PC set its screen to that size
            // Free mouse: a window with a desktop-style pointer, so the cursor can cross to the
            // other local monitors; after launch we strip its frame and fit it above this PC's
            // taskbar. Locked: true full screen with the mouse captured, which is what games
            // that steer with the mouse need.
            if (s.FreeMouse) args += " --display-mode windowed --absolute-mouse --capture-system-keys never";
            else args += " --display-mode fullscreen --no-absolute-mouse --capture-system-keys fullscreen";
            if (s.LowLatency) args += " --no-vsync --no-frame-pacing --video-decoder hardware";
            else args += " --vsync --frame-pacing";
            args += s.Stats ? " --performance-overlay" : " --no-performance-overlay";
            // "Automatic" quality: the viewer's own default is 80 Mbps at 4K, which most home
            // networks (Wi-Fi especially) can't hold. Use about half of that, scaled by picture
            // size and frame rate, between 10 and 60 Mbps.
            int kbps = s.Bitrate;
            if (kbps <= 0)
            {
                string[] wh = res.ToLower().Split('x');
                int w = 1920, hgt = 1080;
                if (wh.Length == 2) { int.TryParse(wh[0], out w); int.TryParse(wh[1], out hgt); }
                double mbps = (w * (double)hgt / 1000000.0) * 5.0 * Math.Pow(s.Fps / 60.0, 0.6);
                kbps = (int)(Math.Max(10, Math.Min(60, mbps)) * 1000);
            }
            args += " --bitrate " + kbps;
            if (s.ExtraArgs.Length > 0) args += " " + s.ExtraArgs;
            Process viewer = Run(moonlight, args);

            if (s.FreeMouse)
            {
                Thread fit = new Thread(delegate() { try { Win.KeepAboveTaskbar(viewer, "SDL_app", work); } catch { } });
                fit.IsBackground = true;
                fit.Start();
            }
            if (s.Clipboard && h.Password.Length > 0)
            {
                string address = h.Address;
                byte[] keys = ClipLink.Keys(h.Password);
                Thread clip = new Thread(delegate() { ShareClipboard(viewer, address, keys); });
                clip.SetApartmentState(ApartmentState.STA);
                clip.IsBackground = true;
                clip.Start();
            }
            return viewer;
        }

        public static bool Exited(Process p)
        {
            try { return p.HasExited; } catch { return true; }
        }

        // While the remote screen is open, keep a clipboard link to the remote PC's agent.
        static void ShareClipboard(Process viewer, string address, byte[] keys)
        {
            while (!Exited(viewer))
            {
                try
                {
                    using (TcpClient c = new TcpClient())
                    {
                        IAsyncResult r = c.BeginConnect(address, ClipLink.Port, null, null);
                        if (r.AsyncWaitHandle.WaitOne(2000))
                        {
                            c.EndConnect(r);
                            ClipLink.Run(c, keys, delegate { return !Exited(viewer); });
                        }
                    }
                }
                catch { }
                for (int i = 0; i < 30 && !Exited(viewer); i++) Thread.Sleep(100);
            }
        }

        static void EnsurePaired(RemoteHost h, string moonlight)
        {
            try
            {
                string clients = Sunshine.Http(h, "GET", "/api/clients/list", null, 5000);
                if (clients.IndexOf("\"" + Environment.MachineName + "\"", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    h.Paired = true;
                    return;
                }
            }
            catch { }

            string pin = new Random().Next(0, 10000).ToString("D4");
            Process p = Run(moonlight, "pair " + Quote(h.StreamAddress) + " --pin " + pin);
            bool ok = ApprovePin(h, pin);
            if (ok) p.WaitForExit(15000);
            try { if (!p.HasExited) p.Kill(); } catch { }
            if (!ok) throw new Exception("Pairing did not complete");
            h.Paired = true;
        }

        // The viewer asks the host to pair; the host then waits for the PIN to be
        // confirmed on its side. With the host's login we confirm it ourselves.
        static bool ApprovePin(RemoteHost h, string pin)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < giveUp)
            {
                Thread.Sleep(700);
                string id = null;
                bool listSupported = false;
                try
                {
                    object r = Json.Parse(Sunshine.Http(h, "GET", "/api/pin", null, 4000));
                    System.Collections.IEnumerable pending = Json.Get(r, "pairings") as System.Collections.IEnumerable;
                    if (pending != null)
                    {
                        listSupported = true;
                        foreach (object o in pending) id = Json.Str(o, "id", null);
                    }
                }
                catch { }
                if (listSupported && id == null) continue;   // request hasn't arrived yet

                Dictionary<string, object> body = new Dictionary<string, object>();
                body["pin"] = pin;
                body["name"] = Environment.MachineName;
                if (id != null) body["pairing_id"] = id;
                try
                {
                    object r = Json.Parse(Sunshine.Http(h, "POST", "/api/pin", Json.Write(body), 15000));
                    if (Json.Bool(r, "status")) return true;
                }
                catch { }
            }
            return false;
        }

        // Makes sure the host engine has the wanted settings ("" = engine default).
        // Restarts the engine only when something actually changes.
        static void ConfigureHost(RemoteHost h, Dictionary<string, string> want, Action<string> status)
        {
            Dictionary<string, object> cfg = Sunshine.GetConfig(h);
            string output;
            want.TryGetValue("output_name", out output);
            bool change = false, monitorChange = false;
            foreach (KeyValuePair<string, string> kv in want)
            {
                if (Json.Str(cfg, kv.Key, "") == kv.Value) continue;
                change = true;
                if (kv.Key == "output_name") monitorChange = true;
            }
            if (output != null && !monitorChange) h.CurrentOutput = output;
            if (!change) return;
            status(monitorChange ? "Switching monitor..." : "Tuning the connection...");

            // GET returns the config file plus three informational keys; POST replaces
            // the whole file, so send everything back except those three.
            cfg.Remove("status");
            cfg.Remove("platform");
            cfg.Remove("version");
            foreach (KeyValuePair<string, string> kv in want)
            {
                if (kv.Value.Length == 0) cfg.Remove(kv.Key); else cfg[kv.Key] = kv.Value;
            }
            string reply = Sunshine.Http(h, "POST", "/api/config", Json.Write(cfg), 8000);
            object parsed = null;
            try { parsed = Json.Parse(reply); } catch { }
            if (!Json.Bool(parsed, "status")) throw new Exception("The remote PC did not accept the change");

            // The capture monitor is only read at startup, so restart the host engine and wait.
            try { Sunshine.Http(h, "POST", "/api/restart", null, 4000); } catch { }
            Thread.Sleep(2000);
            DateTime giveUp = DateTime.UtcNow.AddSeconds(40);
            while (true)
            {
                try { Sunshine.GetConfig(h); if (Sunshine.PortOpen(h.Address, h.Port, 800)) break; }
                catch { }
                if (DateTime.UtcNow > giveUp) throw new Exception("The PC did not come back after the change");
                Thread.Sleep(500);
            }
            Thread.Sleep(500);
            if (output != null) h.CurrentOutput = output;
            h.MonitorsAt = DateTime.MinValue;
        }

        // Look for hosts on the local network: anything on our /24 with the stream port open.
        public static List<Found> Scan(ICollection<string> known)
        {
            List<string> own = new List<string>(), prefixes = new List<string>();
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties props = ni.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (UnicastIPAddressInformation a in props.UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ip = a.Address.ToString();
                    own.Add(ip);
                    string pre = ip.Substring(0, ip.LastIndexOf('.') + 1);
                    if (!prefixes.Contains(pre)) prefixes.Add(pre);
                }
            }

            List<KeyValuePair<string, Socket>> socks = new List<KeyValuePair<string, Socket>>();
            foreach (string pre in prefixes)
            {
                for (int i = 1; i < 255; i++)
                {
                    string ip = pre + i;
                    if (own.Contains(ip)) continue;
                    Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try { s.BeginConnect(IPAddress.Parse(ip), 47989, null, null); socks.Add(new KeyValuePair<string, Socket>(ip, s)); }
                    catch { s.Close(); }
                }
            }
            Thread.Sleep(1000);
            List<Found> found = new List<Found>();
            foreach (KeyValuePair<string, Socket> kv in socks)
            {
                bool open = false;
                try { open = kv.Value.Connected; } catch { }
                try { kv.Value.Close(); } catch { }
                if (!open || known.Contains(kv.Key)) continue;
                Found f = new Found();
                f.Address = kv.Key;
                f.Name = ServerName(kv.Key);
                found.Add(f);
            }
            return found;
        }

        static string ServerName(string ip)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://" + ip + ":47989/serverinfo");
                req.Timeout = 2500;
                req.Proxy = null;
                using (WebResponse resp = req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream()))
                {
                    Match m = Regex.Match(r.ReadToEnd(), "<hostname>(.*?)</hostname>");
                    if (m.Success && m.Groups[1].Value.Trim().Length > 0) return WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                }
            }
            catch { }
            return ip;
        }

        static Process Run(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Path.GetDirectoryName(exe);
            return Process.Start(psi);
        }

        static string Quote(string s) { return "\"" + s.Replace("\"", "") + "\""; }
    }

    // ------------------------------------------------------- viewer window fit

    static class Win
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetStyle(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetStyle(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

        // Asks the viewer to close its remote screen the normal way (so the session ends
        // cleanly), and only forces it if it doesn't go.
        public static void Close(Process viewer, string classPrefix)
        {
            try
            {
                IntPtr hwnd = Find(viewer.Id, classPrefix);
                if (hwnd != IntPtr.Zero) PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE
                if (hwnd == IntPtr.Zero || !viewer.WaitForExit(5000)) viewer.Kill();
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

        // The taskbar's actual on-screen colour: the most common pixel along a line just
        // inside its top edge (above the icons). Works for dark, light and accent taskbars.
        public static bool TaskbarColor(out Color color)
        {
            color = Colors.Black;
            try
            {
                RECT r;
                IntPtr bar = FindWindow("Shell_TrayWnd", null);
                if (bar == IntPtr.Zero || !GetWindowRect(bar, out r) || r.R - r.L < 50) return false;
                int w = r.R - r.L;
                using (SD.Bitmap bmp = new SD.Bitmap(w, 1))
                {
                    using (SD.Graphics g = SD.Graphics.FromImage(bmp)) g.CopyFromScreen(r.L, r.T + 4, 0, 0, new SD.Size(w, 1));
                    Dictionary<int, int> counts = new Dictionary<int, int>();
                    int best = 0, bestCount = 0;
                    for (int x = 0; x < w; x += 5)
                    {
                        int argb = bmp.GetPixel(x, 0).ToArgb(), n;
                        counts.TryGetValue(argb, out n);
                        counts[argb] = ++n;
                        if (n > bestCount) { bestCount = n; best = argb; }
                    }
                    SD.Color c = SD.Color.FromArgb(best);
                    color = Color.FromRgb(c.R, c.G, c.B);
                    return true;
                }
            }
            catch { return false; }
        }

        const long Frame = 0x00C00000 | 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000;   // caption, sizing border, system menu, min, max

        static IntPtr Find(int pid, string classPrefix)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hwnd, IntPtr l)
            {
                uint owner;
                GetWindowThreadProcessId(hwnd, out owner);
                if (owner != (uint)pid || !IsWindowVisible(hwnd)) return true;
                StringBuilder name = new StringBuilder(128);
                GetClassName(hwnd, name, 128);
                if (!name.ToString().StartsWith(classPrefix, StringComparison.Ordinal)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        // Keeps the viewer's window frameless and exactly filling "work" (the part of the
        // chosen monitor that the local taskbar doesn't use) for as long as the viewer runs.
        // An empty "work" means: whichever monitor the window is already on.
        // If the user switches the viewer to true full screen, it is left alone.
        public static void KeepAboveTaskbar(Process viewer, string classPrefix, SD.Rectangle work)
        {
            while (true)
            {
                try { if (viewer.HasExited) return; } catch { return; }
                IntPtr hwnd = Find(viewer.Id, classPrefix);
                if (hwnd == IntPtr.Zero || IsIconic(hwnd)) { Thread.Sleep(250); continue; }

                MONITORINFO mi = new MONITORINFO();
                mi.Size = Marshal.SizeOf(typeof(MONITORINFO));
                RECT r;
                if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi) && GetWindowRect(hwnd, out r))
                {
                    if (work.IsEmpty) work = new SD.Rectangle(mi.Work.L, mi.Work.T, mi.Work.R - mi.Work.L, mi.Work.B - mi.Work.T);
                    bool fullScreen = r.L == mi.Monitor.L && r.T == mi.Monitor.T && r.R == mi.Monitor.R && r.B == mi.Monitor.B;
                    bool fits = r.L == work.Left && r.T == work.Top && r.R == work.Right && r.B == work.Bottom;
                    long style = GetStyle(hwnd, -16).ToInt64();
                    if (!fullScreen && (!fits || (style & Frame) != 0))
                    {
                        SetStyle(hwnd, -16, new IntPtr(style & ~Frame));
                        SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, work.Width, work.Height, 0x0020 | 0x0004 | 0x0010);
                    }
                    // No taskbar button for the remote screen: mark it as a tool window.
                    // The taskbar only notices while the window is hidden, hence hide/show.
                    long ex = GetStyle(hwnd, -20).ToInt64();
                    if (!fullScreen && (ex & 0x80) == 0)
                    {
                        ShowWindow(hwnd, 0);
                        SetStyle(hwnd, -20, new IntPtr((ex | 0x80) & ~0x40000L));
                        ShowWindow(hwnd, 5);
                        SetForegroundWindow(hwnd);
                    }
                }
                Thread.Sleep(700);
            }
        }
    }

    // ------------------------------------------------------------- UI pieces

    static class Ui
    {
        // These follow the taskbar's colour (see SetBase), so they are live, unfrozen brushes.
        public static readonly SolidColorBrush Bg = M("#1B1C20"), Card = M("#26282E"), Line = M("#3A3D45"), Chip = M("#363940"),
            Text = M("#F2F3F5"), Dim = M("#9CA0AA");
        public static readonly Brush Accent = B("#3B82F6"), Good = B("#2ECC71"), Off = B("#6B6F78"), Bad = B("#F0616D");

        static SolidColorBrush M(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        static Color Shift(Color c, int by)
        {
            return Color.FromRgb((byte)Math.Max(0, Math.Min(255, c.R + by)), (byte)Math.Max(0, Math.Min(255, c.G + by)), (byte)Math.Max(0, Math.Min(255, c.B + by)));
        }

        // Makes the window the given colour (the taskbar's), with cards, buttons and lines a
        // few shades off it, and text that stays readable on a light or dark base.
        public static void SetBase(Color c)
        {
            bool light = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 140;
            Bg.Color = c;
            Card.Color = Shift(c, light ? -14 : 13);
            Chip.Color = Shift(c, light ? -30 : 30);
            Line.Color = Shift(c, light ? -46 : 42);
            Text.Color = light ? Color.FromRgb(0x14, 0x14, 0x16) : Color.FromRgb(0xF2, 0xF3, 0xF5);
            Dim.Color = light ? Color.FromRgb(0x55, 0x58, 0x60) : Color.FromRgb(0x9C, 0xA0, 0xAA);
        }

        static readonly ControlTemplate ButtonTemplate = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
            "<Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' " +
            "BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/></Trigger>" +
            "<Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.7'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        static Brush B(string hex)
        {
            SolidColorBrush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static Button Btn(string text, Brush bg, Action click)
        {
            Button b = new Button();
            b.Content = text;
            b.Template = ButtonTemplate;
            b.Background = bg;
            b.Foreground = Text;
            b.BorderBrush = Line;
            b.BorderThickness = new Thickness(bg == Brushes.Transparent ? 1 : 0);
            b.Padding = new Thickness(12, 6, 12, 7);
            b.FontSize = 13;
            b.Cursor = Cursors.Hand;
            b.Focusable = false;
            if (click != null) b.Click += delegate { click(); };
            return b;
        }

        // A square button showing one glyph from Windows' built-in icon font; the tooltip
        // carries the words.
        public static Button Icon(string glyph, string tip, Brush bg, Action click)
        {
            Button b = Btn(glyph, bg, click);
            b.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            b.FontSize = 13;
            b.Padding = new Thickness(0);
            b.Width = 30;
            b.Height = 26;
            b.ToolTip = tip;
            return b;
        }

        public static TextBlock Txt(string s, double size, Brush fg, bool bold)
        {
            TextBlock t = new TextBlock();
            t.Text = s;
            t.FontSize = size;
            t.Foreground = fg;
            t.TextWrapping = TextWrapping.Wrap;
            if (bold) t.FontWeight = FontWeights.SemiBold;
            return t;
        }

        public static void Style(Control c)
        {
            c.Background = Card;
            c.Foreground = Text;
            c.BorderBrush = Line;
            c.Padding = new Thickness(8, 6, 8, 6);
            c.FontSize = 13;
            c.Margin = new Thickness(0, 4, 0, 12);
        }

        // A row of mutually exclusive choices.
        public static WrapPanel Choices(string[] labels, int selected, Action<int> pick)
        {
            WrapPanel w = new WrapPanel();
            w.Margin = new Thickness(0, 6, 0, 14);
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                Button b = Btn(labels[i], i == selected ? Accent : Chip, delegate { pick(index); });
                b.Margin = new Thickness(0, 0, 6, 6);
                w.Children.Add(b);
            }
            return w;
        }
    }

    // ----------------------------------------------------------- main window

    class MainWindow : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Tip = "Ctrl+Alt+Shift+Q leaves a remote screen.";

        Settings settings = new Settings();
        List<Found> found = new List<Found>();
        readonly ContentControl body = new ContentControl();
        readonly TextBlock footer = Ui.Txt(Tip, 12, Ui.Dim, false);
        readonly DispatcherTimer timer = new DispatcherTimer();
        Button scanButton;
        string page = "main", lastSig;

        public MainWindow()
        {
            try { settings = Config.Load(); }
            catch (Exception ex) { footer.Text = "Could not read saved PCs: " + ex.Message; }

            Title = "Remote";
            Width = 410;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 640;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            try
            {
                using (SD.Icon ico = Program.MakeIcon())
                    Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }

            Border shell = new Border();
            shell.Margin = new Thickness(10);
            shell.CornerRadius = new CornerRadius(12);
            shell.Background = Ui.Bg;
            shell.BorderBrush = Ui.Line;
            shell.BorderThickness = new Thickness(1);
            DropShadowEffect shadow = new DropShadowEffect();
            shadow.BlurRadius = 18; shadow.ShadowDepth = 2; shadow.Opacity = 0.45;
            shell.Effect = shadow;

            DockPanel dock = new DockPanel();
            shell.Child = dock;

            // Header: title on the left, actions on the right. Drag it to move the window.
            Border header = new Border();
            header.Background = Brushes.Transparent;
            header.Padding = new Thickness(14, 10, 8, 8);
            header.MouseLeftButtonDown += delegate { try { DragMove(); } catch { } };
            DockPanel hp = new DockPanel();
            header.Child = hp;
            StackPanel actions = new StackPanel();
            actions.Orientation = Orientation.Horizontal;
            scanButton = Ui.Icon("\uE721", "Find PCs on your network", Ui.Chip, Scan);
            foreach (Button b in new Button[] {
                scanButton,
                Ui.Icon("\uE710", "Add a PC", Ui.Chip, delegate { ShowEdit(null, "", ""); }),
                Ui.Icon("\uE713", "Settings", Ui.Chip, ShowSettings),
                Ui.Icon("\uE8BB", "Close", Brushes.Transparent, Hide) })
            {
                b.Margin = new Thickness(5, 0, 0, 0);
                actions.Children.Add(b);
            }
            ((Button)actions.Children[3]).BorderThickness = new Thickness(0);
            ((Button)actions.Children[3]).FontSize = 10;
            DockPanel.SetDock(actions, Dock.Right);
            hp.Children.Add(actions);
            TextBlock title = Ui.Txt("Remote", 14, Ui.Text, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            hp.Children.Add(title);
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            footer.Margin = new Thickness(14, 4, 14, 10);
            footer.FontSize = 11;
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);

            body.Margin = new Thickness(12, 2, 12, 0);
            body.MaxHeight = 520;
            body.Focusable = false;
            dock.Children.Add(body);
            Content = shell;

            SizeChanged += delegate(object s, SizeChangedEventArgs e)
            {
                if (e.HeightChanged && e.PreviousSize.Height > 0) Top += e.PreviousSize.Height - e.NewSize.Height;
            };
            Closing += delegate(object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = true; Hide(); };
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Escape) return;
                if (page == "main") Hide(); else ShowMain();
            };

            AdoptSessions();
            ShowMain();
            RefreshAll();
            WriteScreenSizes();
            timer.Interval = TimeSpan.FromSeconds(15);
            timer.Tick += delegate { RefreshAll(); };
            timer.Start();
        }

        // host-setup reads this list so the remote PC's virtual screen can offer exactly the
        // sizes of this PC's monitors (with and without the taskbar).
        static void WriteScreenSizes()
        {
            try
            {
                string dir = Path.Combine(Config.Dir, "host");
                if (!Directory.Exists(dir)) return;
                List<string> sizes = new List<string>();
                foreach (WF.Screen sc in WF.Screen.AllScreens)
                    foreach (SD.Rectangle r in new SD.Rectangle[] { sc.WorkingArea, sc.Bounds })
                    {
                        string size = (r.Width & ~1) + "x" + (r.Height & ~1);
                        if (!sizes.Contains(size)) sizes.Add(size);
                    }
                File.WriteAllLines(Path.Combine(dir, "screen-sizes.txt"), sizes.ToArray());
            }
            catch { }
        }

        public void ShowNearTray()
        {
            Color bar;
            if (Win.TaskbarColor(out bar)) Ui.SetBase(bar);
            Rect wa = SystemParameters.WorkArea;
            Show();
            Left = wa.Right - ActualWidth;
            Top = wa.Bottom - ActualHeight;
            Topmost = true;    // raise above an open remote screen even when Windows won't hand us focus
            Topmost = false;
            Activate();
            RefreshAll();
        }

        public void Toggle()
        {
            if (IsVisible && IsActive) Hide(); else ShowNearTray();
        }

        // ---- main page: one card per PC

        void ShowMain()
        {
            page = "main";
            lastSig = null;
            Rebuild();
        }

        void Rebuild()
        {
            if (page != "main") return;
            StringBuilder sig = new StringBuilder();
            foreach (RemoteHost h in settings.Hosts)
                sig.Append(h.Name).Append('|').Append(h.Address).Append('|').Append(h.Online).Append('|').Append(h.Busy).Append('|')
                   .Append(h.Status).Append('|').Append(h.Error).Append('|').Append(h.ApiError).Append('|').Append(h.CurrentOutput).Append('|')
                   .Append(h.Monitors == null ? -1 : h.Monitors.Count).Append('|').Append(h.HasApi).Append('|').Append(h.Paired).Append('|').Append(Live(h)).Append('\n');
            foreach (Found f in found) sig.Append(f.Address).Append('\n');
            if (sig.ToString() == lastSig) return;
            lastSig = sig.ToString();

            StackPanel list = new StackPanel();
            foreach (RemoteHost h in settings.Hosts) list.Children.Add(HostCard(h));
            if (found.Count > 0)
            {
                TextBlock t = Ui.Txt("Found on your network", 12, Ui.Dim, true);
                t.Margin = new Thickness(2, 6, 0, 8);
                list.Children.Add(t);
                foreach (Found f in found) list.Children.Add(FoundCard(f));
            }
            if (settings.Hosts.Count == 0 && found.Count == 0)
            {
                TextBlock empty = Ui.Txt("No PCs yet.\n\nRun host-setup on each PC you want to view, then click the search button. " +
                    "You can also click the + button and type its address.", 13, Ui.Dim, false);
                empty.Margin = new Thickness(2, 10, 2, 10);
                list.Children.Add(empty);
            }
            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sv.Focusable = false;
            sv.Content = list;
            body.Content = sv;
        }

        Border CardShell(UIElement child)
        {
            Border card = new Border();
            card.Background = Ui.Card;
            card.CornerRadius = new CornerRadius(10);
            card.Padding = new Thickness(12, 8, 10, 9);
            card.Margin = new Thickness(0, 0, 0, 6);
            card.Child = child;
            return card;
        }

        // One slim row per PC: status dot, name and status on the left, actions on the right.
        UIElement HostCard(RemoteHost h)
        {
            bool canConnect = h.Online && !h.Busy;
            bool live = Live(h);

            string status; Brush color = Ui.Dim;
            if (h.Busy) { status = h.Status ?? "Working..."; color = Ui.Accent; }
            else if (h.Error != null) { status = h.Error; color = Ui.Bad; }
            else if (!h.Online) status = "Offline";
            else if (!h.HasApi) status = "Online  \u00B7  add its password in Edit";
            else if (h.ApiError != null) { status = h.ApiError; color = Ui.Bad; }
            else status = "Online";

            // Which screens of that PC to offer. If it has a virtual screen, that is the only
            // choice: it is the one that fits this PC exactly.
            List<RemoteMonitor> shown = new List<RemoteMonitor>();
            RemoteMonitor virt = null;
            if (h.HasApi && h.Monitors != null)
            {
                foreach (RemoteMonitor m in h.Monitors)
                {
                    if (m.Virtual && virt == null) virt = m;
                    if (m.Active && !m.Virtual) shown.Add(m);
                }
            }

            DockPanel row = new DockPanel();
            Button edit = Ui.Icon("\uE70F", "Edit this PC", Brushes.Transparent, delegate { ShowEdit(h, "", ""); });
            edit.Margin = new Thickness(6, 0, 0, 0);
            edit.VerticalAlignment = VerticalAlignment.Center;
            edit.IsEnabled = !h.Busy;
            DockPanel.SetDock(edit, Dock.Right);
            row.Children.Add(edit);

            if (live)
            {
                // A remote screen for this PC is already open: offer to close it instead.
                Button stop = Ui.Icon("\uE71A", "Close this remote screen", Ui.Chip, delegate { Stop(h); });
                stop.Foreground = Ui.Bad;
                stop.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(stop, Dock.Right);
                row.Children.Add(stop);
            }
            else if (virt != null || shown.Count <= 1)
            {
                string target = virt != null ? virt.Id : null;   // null: whatever screen it is set to
                Button connect = Ui.Icon("\uE768", virt != null ? "Connect (virtual screen: fits this PC exactly)" : "Connect", Ui.Accent, delegate { Connect(h, target); });
                connect.BorderThickness = new Thickness(1);
                connect.BorderBrush = Ui.Accent;
                connect.VerticalAlignment = VerticalAlignment.Center;
                connect.IsEnabled = canConnect;
                DockPanel.SetDock(connect, Dock.Right);
                row.Children.Add(connect);
            }

            System.Windows.Shapes.Ellipse dot = new System.Windows.Shapes.Ellipse();
            dot.Width = 9; dot.Height = 9;
            dot.Fill = h.Online ? Ui.Good : Ui.Off;
            dot.Margin = new Thickness(0, 1, 9, 0);
            dot.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(dot);

            StackPanel text = new StackPanel();
            text.VerticalAlignment = VerticalAlignment.Center;
            TextBlock name = Ui.Txt(h.Name, 14, Ui.Text, true);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(name);
            TextBlock st = Ui.Txt(status, 11.5, color, false);
            st.TextWrapping = TextWrapping.NoWrap;
            st.TextTrimming = TextTrimming.CharacterEllipsis;
            st.ToolTip = status;
            text.Children.Add(st);
            row.Children.Add(text);

            if (live || virt != null || shown.Count <= 1) return CardShell(row);

            // Several real monitors and no virtual screen: one small button per monitor.
            StackPanel p = new StackPanel();
            p.Children.Add(row);
            WrapPanel mons = new WrapPanel();
            mons.Margin = new Thickness(18, 8, 0, 0);
            bool currentShown = false;
            foreach (RemoteMonitor m in shown) if (m.Id == h.CurrentOutput) currentShown = true;
            foreach (RemoteMonitor m in shown)
            {
                RemoteMonitor mon = m;
                bool current = mon.Id == h.CurrentOutput || (!currentShown && mon.Primary);
                string label = mon.Name;
                if (mon.Width > 0) label += "  " + mon.Width + " \u00D7 " + mon.Height;
                Button b = Ui.Btn(label, current ? Ui.Accent : Ui.Chip, delegate { Connect(h, mon.Id); });
                b.FontSize = 12;
                b.Padding = new Thickness(10, 5, 10, 6);
                b.Margin = new Thickness(0, 0, 6, 6);
                b.IsEnabled = canConnect;
                mons.Children.Add(b);
            }
            p.Children.Add(mons);
            return CardShell(p);
        }

        UIElement FoundCard(Found f)
        {
            DockPanel row = new DockPanel();
            Button add = Ui.Icon("\uE710", "Add this PC", Ui.Accent, delegate { ShowEdit(null, f.Name, f.Address); });
            add.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(add, Dock.Right);
            row.Children.Add(add);
            StackPanel text = new StackPanel();
            text.Children.Add(Ui.Txt(f.Name, 14, Ui.Text, true));
            text.Children.Add(Ui.Txt(f.Address, 12, Ui.Dim, false));
            row.Children.Add(text);
            return CardShell(row);
        }

        // ---- actions

        void RefreshAll()
        {
            foreach (RemoteHost host in settings.Hosts)
            {
                RemoteHost h = host;
                if (Interlocked.Exchange(ref h.Refreshing, 1) == 1) continue;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Remote.Refresh(h); }
                    catch { }
                    finally { h.Refreshing = 0; }
                    Dispatcher.BeginInvoke((Action)Rebuild);
                });
            }
        }

        void Connect(RemoteHost h, string output)
        {
            if (h.Busy || Live(h)) return;
            h.Busy = true;
            h.Error = null;
            h.Status = "Connecting...";
            Rebuild();
            // The remote screen opens on the monitor this window is on.
            WF.Screen screen = WF.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            SD.Rectangle work = screen.WorkingArea, bounds = screen.Bounds;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                Process viewer = null;
                try
                {
                    viewer = Remote.Connect(h, output, settings, work, bounds, delegate(string s) { h.Status = s; Dispatcher.BeginInvoke((Action)Rebuild); });
                    ok = true;
                }
                catch (Exception ex) { h.Error = Sunshine.Explain(ex); }
                h.Viewer = viewer;
                h.Busy = false;
                h.Status = null;
                if (viewer != null)
                {
                    // Put the play button back as soon as the remote screen closes.
                    try
                    {
                        viewer.EnableRaisingEvents = true;
                        viewer.Exited += delegate { Dispatcher.BeginInvoke((Action)Rebuild); };
                    }
                    catch { }
                }
                Dispatcher.BeginInvoke((Action)delegate
                {
                    Save();
                    Rebuild();
                    if (ok) Hide();
                });
            });
        }

        // If remote screens are already open when this app starts (for example after it was
        // restarted), recognise them so their PCs show the stop button, not play.
        void AdoptSessions()
        {
            try
            {
                using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'Moonlight.exe'"))
                {
                    foreach (System.Management.ManagementBaseObject o in q.Get())
                    {
                        string line = o["CommandLine"] as string;
                        if (line == null) continue;
                        foreach (RemoteHost h in settings.Hosts)
                        {
                            if (line.IndexOf("stream \"" + h.StreamAddress + "\"", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            Process p = Process.GetProcessById(Convert.ToInt32(o["ProcessId"]));
                            h.Viewer = p;
                            p.EnableRaisingEvents = true;
                            p.Exited += delegate { Dispatcher.BeginInvoke((Action)Rebuild); };
                            if (line.IndexOf("--display-mode windowed", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                Thread fit = new Thread(delegate() { try { Win.KeepAboveTaskbar(p, "SDL_app", SD.Rectangle.Empty); } catch { } });
                                fit.IsBackground = true;
                                fit.Start();
                            }
                        }
                    }
                }
            }
            catch { }
        }

        static bool Live(RemoteHost h)
        {
            Process p = h.Viewer;
            return p != null && !Remote.Exited(p);
        }

        void Stop(RemoteHost h)
        {
            Process p = h.Viewer;
            if (p == null) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Win.Close(p, "SDL_app");
                Dispatcher.BeginInvoke((Action)Rebuild);
            });
        }

        void Scan()
        {
            scanButton.IsEnabled = false;
            footer.Text = "Looking for PCs on your network...";
            List<string> known = new List<string>();
            foreach (RemoteHost h in settings.Hosts) known.Add(h.Address);
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Found> result = new List<Found>();
                try { result = Remote.Scan(known); } catch { }
                Dispatcher.BeginInvoke((Action)delegate
                {
                    found = result;
                    scanButton.IsEnabled = true;
                    footer.Text = result.Count == 0
                        ? "No new PCs found. Run host-setup on the PC you want to view, then try again."
                        : "Found " + result.Count + " new PC" + (result.Count == 1 ? "" : "s") + ".";
                    Rebuild();
                });
            });
        }

        void Save()
        {
            try { Config.Save(settings); }
            catch (Exception ex) { footer.Text = "Could not save: " + ex.Message; }
        }

        // ---- add / edit page

        void ShowEdit(RemoteHost existing, string presetName, string presetAddress)
        {
            page = "edit";
            StackPanel p = new StackPanel();
            TextBlock head = Ui.Txt(existing == null ? "Add a PC" : "Edit " + existing.Name, 15, Ui.Text, true);
            head.Margin = new Thickness(0, 4, 0, 14);
            p.Children.Add(head);

            TextBox name = new TextBox(), address = new TextBox();
            PasswordBox password = new PasswordBox();
            name.Text = existing != null ? existing.Name : presetName;
            address.Text = existing != null ? existing.Address : presetAddress;
            password.Password = existing != null ? existing.Password : "";
            name.CaretBrush = address.CaretBrush = password.CaretBrush = Ui.Text;
            p.Children.Add(Ui.Txt("Name", 12, Ui.Dim, false));
            Ui.Style(name); p.Children.Add(name);
            p.Children.Add(Ui.Txt("Address (IP or computer name)", 12, Ui.Dim, false));
            Ui.Style(address); p.Children.Add(address);
            p.Children.Add(Ui.Txt("Password you chose in host-setup on that PC", 12, Ui.Dim, false));
            Ui.Style(password); p.Children.Add(password);

            TextBlock problem = Ui.Txt("", 12, Ui.Bad, false);
            DockPanel buttons = new DockPanel();
            buttons.Margin = new Thickness(0, 6, 0, 8);
            buttons.LastChildFill = false;
            Button save = Ui.Btn(existing == null ? "Add" : "Save", Ui.Accent, delegate
            {
                string addr = address.Text.Trim();
                if (addr.Length == 0) { problem.Text = "Enter the PC's address."; return; }
                RemoteHost h = existing ?? new RemoteHost();
                if (existing == null) settings.Hosts.Add(h);
                if (h.Address != addr || h.Password != password.Password)
                {
                    h.Paired = h.Address == addr && h.Paired;
                    h.Monitors = null;
                    h.MonitorsAt = DateTime.MinValue;
                    h.ApiError = null;
                    h.Error = null;
                }
                h.Address = addr;
                h.Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : addr;
                h.Password = password.Password;
                h.User = h.Password.Length == 0 ? "" : (h.User.Length > 0 ? h.User : Remote.DefaultUser);
                found.RemoveAll(delegate(Found f) { return f.Address == addr; });
                Save();
                ShowMain();
                RefreshAll();
            });
            save.MinWidth = 80;
            Button cancel = Ui.Btn("Cancel", Ui.Chip, ShowMain);
            cancel.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            if (existing != null)
            {
                Button remove = Ui.Btn("Remove this PC", Brushes.Transparent, delegate
                {
                    settings.Hosts.Remove(existing);
                    Save();
                    ShowMain();
                });
                remove.Foreground = Ui.Bad;
                DockPanel.SetDock(remove, Dock.Right);
                buttons.Children.Add(remove);
            }
            p.Children.Add(buttons);
            p.Children.Add(problem);
            body.Content = p;
            name.Focus();
        }

        // ---- settings page

        void ShowSettings()
        {
            page = "settings";
            StackPanel p = new StackPanel();
            TextBlock head = Ui.Txt("Settings", 15, Ui.Text, true);
            head.Margin = new Thickness(0, 4, 0, 14);
            p.Children.Add(head);

            int[] fps = { 30, 60, 90, 120, 144 };
            p.Children.Add(Ui.Txt("Frame rate", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "30", "60", "90", "120", "144" }, Array.IndexOf(fps, settings.Fps),
                delegate(int i) { settings.Fps = fps[i]; Save(); ShowSettings(); }));

            string[] res = { "", "1280x720", "1920x1080", "2560x1440", "3840x2160" };
            p.Children.Add(Ui.Txt("Picture size", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Match this screen", "720p", "1080p", "1440p", "4K" }, Array.IndexOf(res, settings.Resolution),
                delegate(int i) { settings.Resolution = res[i]; Save(); ShowSettings(); }));

            int[] rate = { 0, 10000, 20000, 40000, 80000, 150000 };
            p.Children.Add(Ui.Txt("Quality (higher needs a faster network)", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Automatic", "10 Mbps", "20 Mbps", "40 Mbps", "80 Mbps", "150 Mbps" }, Array.IndexOf(rate, settings.Bitrate),
                delegate(int i) { settings.Bitrate = rate[i]; Save(); ShowSettings(); }));

            p.Children.Add(Ui.Txt("Mouse", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Free: my taskbar and other monitors stay usable", "Locked: full screen, for games" }, settings.FreeMouse ? 0 : 1,
                delegate(int i) { settings.FreeMouse = i == 0; Save(); ShowSettings(); }));

            p.Children.Add(Ui.Txt("Network between the two PCs", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Wi-Fi: extra protection against glitches", "Cable" }, settings.Wifi ? 0 : 1,
                delegate(int i) { settings.Wifi = i == 0; Save(); ShowSettings(); }));

            p.Children.Add(Ui.Txt("Speed", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Lowest delay", "Smoothest picture" }, settings.LowLatency ? 0 : 1,
                delegate(int i) { settings.LowLatency = i == 0; Save(); ShowSettings(); }));

            p.Children.Add(Ui.Txt("Share clipboard (copy on one PC, paste on the other)", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "On", "Off" }, settings.Clipboard ? 0 : 1,
                delegate(int i) { settings.Clipboard = i == 0; Save(); ShowSettings(); }));

            p.Children.Add(Ui.Txt("Show delay numbers on the remote screen", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Off", "On" }, settings.Stats ? 1 : 0,
                delegate(int i) { settings.Stats = i == 1; Save(); ShowSettings(); }));

            p.Children.Add(Ui.Txt("Start with Windows", 12, Ui.Dim, false));
            p.Children.Add(Ui.Choices(new string[] { "Off", "On" }, AutoStart ? 1 : 0,
                delegate(int i) { AutoStart = i == 1; ShowSettings(); }));

            Button done = Ui.Btn("Done", Ui.Accent, ShowMain);
            done.HorizontalAlignment = HorizontalAlignment.Left;
            done.MinWidth = 80;
            done.Margin = new Thickness(0, 6, 0, 0);
            p.Children.Add(done);
            if (Remote.FindMoonlight(settings) == null)
            {
                TextBlock warn = Ui.Txt("The viewer is not installed. Run setup.cmd.", 12, Ui.Bad, false);
                warn.Margin = new Thickness(0, 14, 0, 0);
                p.Children.Add(warn);
            }
            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sv.Focusable = false;
            sv.Content = p;
            body.Content = sv;
        }

        static bool AutoStart
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("CustomRemote") != null;
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("CustomRemote", "\"" + Program.ExePath + "\" --hidden");
                    else k.DeleteValue("CustomRemote", false);
                }
            }
        }
    }

    // ------------------------------------------------------- startup and tray

    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        public static readonly string ExePath = System.Reflection.Assembly.GetExecutingAssembly().Location;

        [STAThread]
        static void Main(string[] args)
        {
            bool first;
            using (Mutex m = new Mutex(true, "CustomRemote.App", out first))
            using (EventWaitHandle showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "CustomRemote.Show"))
            {
                bool hidden = Array.IndexOf(args, "--hidden") >= 0;
                if (!first)
                {
                    if (!hidden) showSignal.Set();   // already running: bring its window up
                    return;
                }
                SetProcessDPIAware();   // so we report the real screen resolution to the viewer

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                MainWindow window = new MainWindow();

                WF.NotifyIcon tray = new WF.NotifyIcon();
                tray.Icon = MakeIcon();
                tray.Text = "Remote";
                WF.ContextMenuStrip menu = new WF.ContextMenuStrip();
                menu.Items.Add("Open Remote", null, delegate { window.ShowNearTray(); });
                menu.Items.Add("Exit", null, delegate { tray.Visible = false; app.Shutdown(); });
                tray.ContextMenuStrip = menu;
                tray.MouseUp += delegate(object s, WF.MouseEventArgs e) { if (e.Button == WF.MouseButtons.Left) window.Toggle(); };
                tray.Visible = true;

                Thread waiter = new Thread(delegate()
                {
                    while (true) { showSignal.WaitOne(); app.Dispatcher.BeginInvoke((Action)window.ShowNearTray); }
                });
                waiter.IsBackground = true;
                waiter.Start();
                ThreadPool.QueueUserWorkItem(delegate { PromoteIcon(tray, app.Dispatcher); });

                if (!hidden) window.ShowNearTray();
                app.Run();
                tray.Dispose();
            }
        }

        // Windows 11 puts new tray icons in the hidden overflow. Ask for this one to be
        // shown on the taskbar itself (same switch as Settings > Taskbar > Other system tray icons).
        static void PromoteIcon(WF.NotifyIcon tray, Dispatcher ui)
        {
            try
            {
                Thread.Sleep(3000);   // Explorer registers the icon shortly after it first appears
                bool changed = false;
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", true))
                {
                    if (root == null) return;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        using (RegistryKey k = root.OpenSubKey(name, true))
                        {
                            string path = k.GetValue("ExecutablePath") as string;
                            if (path == null || !string.Equals(path, ExePath, StringComparison.OrdinalIgnoreCase)) continue;
                            if (k.GetValue("IsPromoted") != null) continue;   // respect a choice the user already made
                            k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                            changed = true;
                        }
                    }
                }
                if (changed) ui.BeginInvoke((Action)delegate { tray.Visible = false; tray.Visible = true; });
            }
            catch { }
        }

        public static SD.Icon MakeIcon()
        {
            using (SD.Bitmap b = new SD.Bitmap(32, 32))
            {
                using (SD.Graphics g = SD.Graphics.FromImage(b))
                using (SD.Pen frame = new SD.Pen(SD.Color.White, 2.5f))
                using (SD.Brush white = new SD.SolidBrush(SD.Color.White))
                {
                    g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                    g.DrawRectangle(frame, 3, 5, 26, 17);
                    g.FillRectangle(white, 14, 23, 4, 4);
                    g.FillRectangle(white, 9, 26, 14, 3);
                    g.FillPolygon(white, new SD.Point[] { new SD.Point(13, 9), new SD.Point(13, 18), new SD.Point(21, 13) });
                }
                return SD.Icon.FromHandle(b.GetHicon());
            }
        }
    }
}
