// Clipboard sharing between the main PC and a remote PC. Used by both programs:
// CustomRemote.exe connects out while a remote screen is open, and
// CustomRemoteHost.exe (on the remote PC) listens.
//
// Text only. Every message is encrypted and signed with keys derived from the
// password chosen in host-setup, so other devices on the network can neither read
// the clipboard nor push text into it.

using System;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using WF = System.Windows.Forms;

namespace CustomRemote
{
    static class ClipLink
    {
        public const int Port = 47995;
        const int MaxChars = 500000;

        [DllImport("user32.dll")]
        static extern uint GetClipboardSequenceNumber();

        // 64 bytes: 32 for encryption, 32 for signing. host-setup.ps1 derives the same bytes.
        public static byte[] Keys(string password)
        {
            using (Rfc2898DeriveBytes k = new Rfc2898DeriveBytes(password, Encoding.UTF8.GetBytes("CustomRemote.clipboard.v1"), 20000))
                return k.GetBytes(64);
        }

        static byte[] Part(byte[] keys, int index)
        {
            byte[] k = new byte[32];
            Buffer.BlockCopy(keys, index * 32, k, 0, 32);
            return k;
        }

        public static void Send(Stream s, byte[] keys, string text)
        {
            using (Aes aes = Aes.Create())
            using (HMACSHA256 mac = new HMACSHA256(Part(keys, 1)))
            {
                aes.Key = Part(keys, 0);
                aes.GenerateIV();
                byte[] plain = Encoding.UTF8.GetBytes(text), cipher;
                using (ICryptoTransform e = aes.CreateEncryptor()) cipher = e.TransformFinalBlock(plain, 0, plain.Length);
                byte[] body = new byte[16 + cipher.Length];
                Buffer.BlockCopy(aes.IV, 0, body, 0, 16);
                Buffer.BlockCopy(cipher, 0, body, 16, cipher.Length);
                byte[] tag = mac.ComputeHash(body);

                int len = body.Length + tag.Length;
                byte[] frame = new byte[4 + len];
                frame[0] = (byte)(len >> 24); frame[1] = (byte)(len >> 16); frame[2] = (byte)(len >> 8); frame[3] = (byte)len;
                Buffer.BlockCopy(body, 0, frame, 4, body.Length);
                Buffer.BlockCopy(tag, 0, frame, 4 + body.Length, tag.Length);
                s.Write(frame, 0, frame.Length);
            }
        }

        // Returns null if the message is malformed or was not made with our keys.
        public static string Receive(Stream s, byte[] keys)
        {
            byte[] head = ReadExactly(s, 4);
            int len = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
            if (len < 16 + 16 + 32 || len > 8 * 1024 * 1024) return null;
            byte[] data = ReadExactly(s, len);
            int bodyLen = len - 32;
            using (HMACSHA256 mac = new HMACSHA256(Part(keys, 1)))
            {
                byte[] tag = mac.ComputeHash(data, 0, bodyLen);
                int diff = 0;
                for (int i = 0; i < 32; i++) diff |= tag[i] ^ data[bodyLen + i];
                if (diff != 0) return null;
            }
            using (Aes aes = Aes.Create())
            {
                aes.Key = Part(keys, 0);
                byte[] iv = new byte[16];
                Buffer.BlockCopy(data, 0, iv, 0, 16);
                aes.IV = iv;
                using (ICryptoTransform d = aes.CreateDecryptor())
                    return Encoding.UTF8.GetString(d.TransformFinalBlock(data, 16, bodyLen - 16));
            }
        }

        static byte[] ReadExactly(Stream s, int count)
        {
            byte[] buf = new byte[count];
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) throw new EndOfStreamException();
                got += n;
            }
            return buf;
        }

        // Keeps the two clipboards in step until the connection drops or alive() turns false.
        // Must run on an STA thread (a Windows clipboard requirement).
        public static void Run(TcpClient client, byte[] keys, Func<bool> alive)
        {
            NetworkStream ns = client.GetStream();
            ns.ReadTimeout = 5000;
            ns.WriteTimeout = 5000;
            uint seen = GetClipboardSequenceNumber();   // only share what is copied from now on
            string last = null;
            while (alive())
            {
                if (client.Client.Poll(0, SelectMode.SelectRead))
                {
                    if (client.Available == 0) return;   // other side closed
                    string text = Receive(ns, keys);
                    if (text == null) return;
                    last = text;
                    try { WF.Clipboard.SetDataObject(text, true, 5, 100); } catch { }
                    seen = GetClipboardSequenceNumber();
                }
                uint now = GetClipboardSequenceNumber();
                if (now != seen)
                {
                    seen = now;
                    string text = null;
                    try { if (WF.Clipboard.ContainsText()) text = WF.Clipboard.GetText(); } catch { }
                    if (!string.IsNullOrEmpty(text) && text != last && text.Length <= MaxChars)
                    {
                        Send(ns, keys, text);
                        last = text;
                    }
                }
                Thread.Sleep(150);
            }
        }
    }
}
