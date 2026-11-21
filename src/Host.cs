// CustomRemoteHost.exe - runs quietly on each remote PC (installed by host-setup).
// Its one job for now is the remote end of clipboard sharing.

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace CustomRemote
{
    static class HostAgent
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (Mutex m = new Mutex(true, "CustomRemote.HostAgent", out first))
            {
                if (!first) return;
                byte[] keys;
                try
                {
                    string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "clip.key");
                    keys = Convert.FromBase64String(File.ReadAllText(file).Trim());
                    if (keys.Length != 64) return;
                }
                catch { return; }

                TcpListener listener = new TcpListener(IPAddress.Any, ClipLink.Port);
                listener.Start();
                while (true)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    Thread t = new Thread(delegate()
                    {
                        try { ClipLink.Run(client, keys, delegate { return true; }); }
                        catch { }
                        finally { try { client.Close(); } catch { } }
                    });
                    t.SetApartmentState(ApartmentState.STA);
                    t.IsBackground = true;
                    t.Start();
                }
            }
        }
    }
}
