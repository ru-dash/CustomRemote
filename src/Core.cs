// CustomRemote - a tray launcher for viewing/controlling other PCs.
//
// Streaming is done by Sunshine (on each remote PC) and Moonlight (on this PC).
// This file is the non-visual core: settings and the Sunshine web API.
// The window and tray icon are in App.cs.
//
// Written for the C# 5 compiler that ships with Windows (see build.cmd), so it
// avoids newer syntax on purpose.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

[assembly: AssemblyTitle("CustomRemote")]
[assembly: AssemblyProduct("CustomRemote")]
[assembly: AssemblyVersion("0.1.0.0")]

namespace CustomRemote
{
    class RemoteMonitor
    {
        public string Id;       // Sunshine device_id, used as output_name
        public string Name;
        public int Width, Height;
        public bool Primary, Active;
        public bool Virtual;    // a virtual screen (no physical monitor), which can take any size
    }

    class RemoteHost
    {
        public string Name = "", Address = "", User = "", Password = "", App = "Desktop";
        public int Port = 47989;

        // Live state, filled in by background refreshes.
        public bool Online;
        public List<RemoteMonitor> Monitors;
        public string CurrentOutput = "";
        public string ApiError;
        public DateTime MonitorsAt = DateTime.MinValue;
        public int Refreshing;
        public Process Viewer;   // the open remote screen for this PC, if any
        public bool Paired;      // saved: this PC has been paired with that host
        public bool Busy;
        public string Status;    // progress text while connecting
        public string Error;     // last connect error

        public bool HasApi { get { return !string.IsNullOrEmpty(User); } }
        public string WebUrl { get { return "https://" + Address + ":" + (Port + 1); } }
        public string StreamAddress { get { return Port == 47989 ? Address : Address + ":" + Port; } }
    }

    class Settings
    {
        public string Moonlight = "", Resolution = "", ExtraArgs = "";
        public int Fps = 60, Bitrate = 0;
        public bool FreeMouse = true;    // true: mouse can leave to your other monitors; false: locked in, for games
        public bool LowLatency = true;   // show frames the moment they arrive
        public bool Wifi = true;         // ask the host for extra error correction, to ride out Wi-Fi packet loss
        public bool Clipboard = true;    // share copied text with the remote PC while connected
        public bool Stats = false;       // on-screen latency numbers
        public List<RemoteHost> Hosts = new List<RemoteHost>();
    }

    static class Json
    {
        static JavaScriptSerializer S()
        {
            JavaScriptSerializer s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            return s;
        }
        public static object Parse(string text) { return S().DeserializeObject(text); }
        public static string Write(object o) { return S().Serialize(o); }

        public static object Get(object obj, string key)
        {
            Dictionary<string, object> d = obj as Dictionary<string, object>;
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v;
            return null;
        }
        public static string Str(object obj, string key, string def)
        {
            object v = Get(obj, key);
            return v == null ? def : Convert.ToString(v, CultureInfo.InvariantCulture);
        }
        public static int Int(object obj, string key, int def)
        {
            int n;
            return int.TryParse(Str(obj, key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : def;
        }
        public static bool Bool(object obj, string key)
        {
            return string.Equals(Str(obj, key, ""), "true", StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- config

    static class Config
    {
        public static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string File = Path.Combine(Dir, "hosts.json");

        public static Settings Load()
        {
            Settings s = new Settings();
            if (!System.IO.File.Exists(File)) { Save(s); return s; }
            object root = Json.Parse(System.IO.File.ReadAllText(File));
            s.Moonlight = Json.Str(root, "moonlight", "");
            s.Resolution = Json.Str(root, "resolution", "");
            s.ExtraArgs = Json.Str(root, "extraArgs", "");
            s.Fps = Json.Int(root, "fps", 60);
            s.Bitrate = Json.Int(root, "bitrate", 0);
            s.FreeMouse = Json.Str(root, "freeMouse", "true").ToLower() != "false";
            s.LowLatency = Json.Str(root, "lowLatency", "true").ToLower() != "false";
            s.Stats = Json.Bool(root, "stats");
            s.Clipboard = Json.Str(root, "clipboard", "true").ToLower() != "false";
            s.Wifi = Json.Str(root, "wifi", "true").ToLower() != "false";
            IEnumerable hosts = Json.Get(root, "hosts") as IEnumerable;
            if (hosts != null)
            {
                foreach (object o in hosts)
                {
                    RemoteHost h = new RemoteHost();
                    h.Address = Json.Str(o, "address", "").Trim();
                    if (h.Address.Length == 0) continue;
                    h.Name = Json.Str(o, "name", h.Address);
                    h.User = Json.Str(o, "user", "");
                    h.Password = Json.Str(o, "password", "");
                    h.App = Json.Str(o, "app", "Desktop");
                    h.Port = Json.Int(o, "port", 47989);
                    h.Paired = Json.Bool(o, "paired");
                    s.Hosts.Add(h);
                }
            }
            return s;
        }

        public static void Save(Settings s)
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine("{");
            b.AppendLine("  \"moonlight\": " + Json.Write(s.Moonlight) + ",");
            b.AppendLine("  \"resolution\": " + Json.Write(s.Resolution) + ",");
            b.AppendLine("  \"fps\": " + s.Fps + ",");
            b.AppendLine("  \"bitrate\": " + s.Bitrate + ",");
            b.AppendLine("  \"freeMouse\": " + (s.FreeMouse ? "true" : "false") + ",");
            b.AppendLine("  \"lowLatency\": " + (s.LowLatency ? "true" : "false") + ",");
            b.AppendLine("  \"stats\": " + (s.Stats ? "true" : "false") + ",");
            b.AppendLine("  \"clipboard\": " + (s.Clipboard ? "true" : "false") + ",");
            b.AppendLine("  \"wifi\": " + (s.Wifi ? "true" : "false") + ",");
            b.AppendLine("  \"extraArgs\": " + Json.Write(s.ExtraArgs) + ",");
            b.AppendLine("  \"hosts\": [");
            for (int i = 0; i < s.Hosts.Count; i++)
            {
                RemoteHost h = s.Hosts[i];
                b.Append("    { \"name\": " + Json.Write(h.Name) + ", \"address\": " + Json.Write(h.Address));
                if (h.Port != 47989) b.Append(", \"port\": " + h.Port);
                b.Append(", \"user\": " + Json.Write(h.User) + ", \"password\": " + Json.Write(h.Password));
                b.Append(", \"app\": " + Json.Write(h.App) + ", \"paired\": " + (h.Paired ? "true" : "false") + " }");
                b.AppendLine(i < s.Hosts.Count - 1 ? "," : "");
            }
            b.AppendLine("  ]");
            b.AppendLine("}");
            System.IO.File.WriteAllText(File, b.ToString());
        }
    }

    // ------------------------------------------------------- Sunshine web API

    static class Sunshine
    {
        static Sunshine()
        {
            // Old .NET defaults don't include modern TLS; Sunshine needs 1.2 or 1.3.
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
        }

        public static string Http(RemoteHost h, string method, string path, string body, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(h.WebUrl + path);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.Proxy = null;
            req.KeepAlive = false;
            req.AllowAutoRedirect = false;
            // Sunshine uses a self-signed certificate, so it can't be validated normally.
            req.ServerCertificateValidationCallback = delegate { return true; };
            req.Headers["Authorization"] = "Basic " +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(h.User + ":" + h.Password));
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(body);
                req.ContentType = "application/json";
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            else if (method != "GET") req.ContentLength = 0;

            using (WebResponse resp = req.GetResponse())
            using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return r.ReadToEnd();
        }

        public static Dictionary<string, object> GetConfig(RemoteHost h)
        {
            string text = Http(h, "GET", "/api/config", null, 5000);
            Dictionary<string, object> d = null;
            try { d = Json.Parse(text) as Dictionary<string, object>; } catch { }
            if (d == null) throw new Exception("unexpected reply (has Sunshine's first-time setup been done?)");
            return d;
        }

        // Sunshine has no "list displays" endpoint, but it logs the list at startup.
        public static List<RemoteMonitor> ParseDisplays(string log)
        {
            const string marker = "Currently available display devices:";
            int at = log.LastIndexOf(marker, StringComparison.Ordinal);
            if (at < 0) return null;
            int start = log.IndexOf('[', at + marker.Length);
            if (start < 0) return null;

            int depth = 0, end = -1;
            bool inString = false;
            for (int i = start; i < log.Length; i++)
            {
                char c = log[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                }
                else if (c == '"') inString = true;
                else if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}')
                {
                    depth--;
                    if (depth == 0) { end = i; break; }
                }
            }
            if (end < 0) return null;

            IEnumerable items;
            string json = log.Substring(start, end - start + 1);
            try { items = Json.Parse(json) as IEnumerable; }
            catch
            {
                // Tolerate unescaped backslashes in device paths such as \\.\DISPLAY1.
                json = System.Text.RegularExpressions.Regex.Replace(json, @"\\\\|\\(?![""/bfnrtu])",
                    delegate(System.Text.RegularExpressions.Match m) { return @"\\"; });
                try { items = Json.Parse(json) as IEnumerable; }
                catch { return null; }
            }
            if (items == null) return null;

            List<RemoteMonitor> list = new List<RemoteMonitor>();
            foreach (object o in items)
            {
                RemoteMonitor m = new RemoteMonitor();
                m.Id = Json.Str(o, "device_id", "");
                if (m.Id.Length == 0) continue;
                m.Name = Json.Str(o, "friendly_name", "");
                if (m.Name.Length == 0) m.Name = Json.Str(o, "display_name", "").Replace("\\\\.\\", "");
                if (m.Name.Length == 0) m.Name = "Display";
                m.Virtual = System.Text.RegularExpressions.Regex.IsMatch(m.Name, "VDD|MTT|Virtual|IDD",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                object info = Json.Get(o, "info");
                if (info != null)
                {
                    m.Active = true;
                    m.Primary = Json.Bool(info, "primary");
                    object res = Json.Get(info, "resolution");
                    m.Width = Json.Int(res, "width", 0);
                    m.Height = Json.Int(res, "height", 0);
                }
                list.Add(m);
            }
            return list;
        }

        public static bool PortOpen(string address, int port, int timeoutMs)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult r = c.BeginConnect(address, port, null, null);
                    if (!r.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    c.EndConnect(r);
                    return true;
                }
            }
            catch { return false; }
        }

        public static string Explain(Exception ex)
        {
            WebException we = ex as WebException;
            if (we != null)
            {
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.Unauthorized) return "wrong Sunshine username or password";
                if (r != null && r.StatusCode == HttpStatusCode.Forbidden) return "Sunshine refused this PC (web UI is limited to the LAN)";
                if (we.Status == WebExceptionStatus.Timeout) return "Sunshine did not answer";
            }
            return ex.Message;
        }
    }
}
