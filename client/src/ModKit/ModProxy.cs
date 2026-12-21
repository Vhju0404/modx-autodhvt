using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ModKit
{
    /// <summary>
    /// Kết nối TCP cho Session_ME &amp; Session_ME2 hỗ trợ Direct, HTTP CONNECT (có/không Basic Auth)
    /// và SOCKS5 (RFC 1928/1929). Bắt buộc FAIL-CLOSED: có ProxySpec nhưng sai định dạng hoặc lỗi handshake
    /// sẽ ném IOException, tuyệt đối không rơi về IP máy thật.
    /// </summary>
    public static class ModProxy
    {
        public static void Connect(TcpClient socket, string targetHost, int targetPort)
        {
            Connect(socket, targetHost, targetPort, ModConfig.ProxySpec);
        }

        public static void Connect(TcpClient socket, string targetHost, int targetPort, string proxySpec)
        {
            if (socket == null) throw new ArgumentNullException(nameof(socket));
            socket.NoDelay = true;

            if (string.IsNullOrWhiteSpace(proxySpec))
            {
                socket.Connect(targetHost, targetPort);
                return;
            }

            if (!TryParse(proxySpec, out bool isSocks5, out string pHost, out int pPort, out string user, out string pass))
                throw new IOException("Invalid proxy specification (fail-closed): " + proxySpec);

            socket.Connect(pHost, pPort);
            NetworkStream stream = socket.GetStream();
            stream.ReadTimeout = 12000;
            stream.WriteTimeout = 12000;

            if (isSocks5)
                HandshakeSocks5(stream, targetHost, targetPort, user, pass);
            else
                HandshakeHttpConnect(stream, targetHost, targetPort, user, pass);

            stream.ReadTimeout = Timeout.Infinite;
            stream.WriteTimeout = Timeout.Infinite;
        }

        public static bool TryParse(string raw, out bool isSocks5, out string host, out int port, out string user, out string pass)
        {
            isSocks5 = false; host = ""; port = 0; user = ""; pass = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();

            if (s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)) { isSocks5 = true; s = s.Substring(9); }
            else if (s.StartsWith("socks://", StringComparison.OrdinalIgnoreCase)) { isSocks5 = true; s = s.Substring(8); }
            else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { isSocks5 = false; s = s.Substring(7); }
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { isSocks5 = false; s = s.Substring(8); }
            else if (s.Contains("://")) return false;

            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);

            int at = s.LastIndexOf('@');
            if (at > 0)
            {
                string auth = s.Substring(0, at);
                string hp = s.Substring(at + 1);
                int c = auth.IndexOf(':');
                if (c >= 0) { user = auth.Substring(0, c); pass = auth.Substring(c + 1); }
                else user = auth;
                string[] parts = hp.Split(':');
                if (parts.Length == 2 && int.TryParse(parts[1], out port) && port > 0 && port <= 65535)
                {
                    host = parts[0].Trim();
                    return host.Length > 0;
                }
                return false;
            }

            string[] seg = s.Split(':');
            if (seg.Length == 2 && int.TryParse(seg[1], out port) && port > 0 && port <= 65535)
            {
                host = seg[0].Trim();
                return host.Length > 0;
            }
            if (seg.Length >= 4 && int.TryParse(seg[1], out port) && port > 0 && port <= 65535)
            {
                host = seg[0].Trim();
                user = seg[2];
                pass = string.Join(":", seg, 3, seg.Length - 3);
                return host.Length > 0;
            }
            return false;
        }

        private static void HandshakeHttpConnect(NetworkStream stream, string targetHost, int targetPort, string user, string pass)
        {
            var sb = new StringBuilder(160);
            sb.Append("CONNECT ").Append(targetHost).Append(':').Append(targetPort).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(targetHost).Append(':').Append(targetPort).Append("\r\n");
            sb.Append("Proxy-Connection: Keep-Alive\r\n");
            if (!string.IsNullOrEmpty(user))
            {
                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
                sb.Append("Proxy-Authorization: Basic ").Append(b64).Append("\r\n");
            }
            sb.Append("\r\n");
            byte[] req = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(req, 0, req.Length);
            stream.Flush();

            using var hdr = new MemoryStream(256);
            byte[] one = new byte[1];
            int state = 0;
            while (hdr.Length < 8192)
            {
                int r = stream.Read(one, 0, 1);
                if (r <= 0) throw new IOException("HTTP proxy closed during CONNECT");
                byte b = one[0];
                hdr.WriteByte(b);
                if (state == 0 && b == '\r') state = 1;
                else if (state == 1 && b == '\n') state = 2;
                else if (state == 2 && b == '\r') state = 3;
                else if (state == 3 && b == '\n') break;
                else state = (b == '\r') ? 1 : 0;
            }
            string resp = Encoding.ASCII.GetString(hdr.ToArray());
            int eol = resp.IndexOf('\n');
            string statusLine = eol > 0 ? resp.Substring(0, eol).Trim() : resp.Trim();
            string[] tok = statusLine.Split(' ');
            if (tok.Length < 2 || tok[1] != "200")
                throw new IOException("HTTP proxy CONNECT refused: " + statusLine);
        }

        private static void HandshakeSocks5(NetworkStream stream, string targetHost, int targetPort, string user, string pass)
        {
            bool hasAuth = !string.IsNullOrEmpty(user);
            byte[] greet = hasAuth ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
            stream.Write(greet, 0, greet.Length);
            stream.Flush();

            byte[] resp = ReadExact(stream, 2);
            if (resp[0] != 0x05 || resp[1] == 0xFF)
                throw new IOException("SOCKS5 proxy rejected auth methods");

            if (resp[1] == 0x02)
            {
                byte[] ub = Encoding.UTF8.GetBytes(user ?? "");
                byte[] pb = Encoding.UTF8.GetBytes(pass ?? "");
                int ul = System.Math.Min(255, ub.Length), pl = System.Math.Min(255, pb.Length);
                byte[] auth = new byte[3 + ul + pl];
                auth[0] = 0x01;
                auth[1] = (byte)ul;
                Buffer.BlockCopy(ub, 0, auth, 2, ul);
                auth[2 + ul] = (byte)pl;
                Buffer.BlockCopy(pb, 0, auth, 3 + ul, pl);
                stream.Write(auth, 0, auth.Length);
                stream.Flush();
                byte[] ar = ReadExact(stream, 2);
                if (ar[1] != 0x00) throw new IOException("SOCKS5 proxy authentication failed");
            }
            else if (resp[1] != 0x00)
            {
                throw new IOException("SOCKS5 unsupported auth method: " + resp[1]);
            }

            byte[] addrBytes;
            byte atyp;
            if (IPAddress.TryParse(targetHost, out IPAddress ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                atyp = 0x01;
                addrBytes = ip.GetAddressBytes();
            }
            else
            {
                atyp = 0x03;
                byte[] dom = Encoding.ASCII.GetBytes(targetHost);
                int dl = System.Math.Min(255, dom.Length);
                addrBytes = new byte[1 + dl];
                addrBytes[0] = (byte)dl;
                Buffer.BlockCopy(dom, 0, addrBytes, 1, dl);
            }

            byte[] req = new byte[4 + addrBytes.Length + 2];
            req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = atyp;
            Buffer.BlockCopy(addrBytes, 0, req, 4, addrBytes.Length);
            req[4 + addrBytes.Length] = (byte)((targetPort >> 8) & 0xFF);
            req[5 + addrBytes.Length] = (byte)(targetPort & 0xFF);
            stream.Write(req, 0, req.Length);
            stream.Flush();

            byte[] head = ReadExact(stream, 4);
            if (head[0] != 0x05 || head[1] != 0x00)
                throw new IOException("SOCKS5 CONNECT failed code=" + head[1]);

            int skip = head[3] == 0x01 ? 6 : head[3] == 0x04 ? 18 : (ReadExact(stream, 1)[0] + 2);
            ReadExact(stream, skip);
        }

        private static byte[] ReadExact(NetworkStream stream, int count)
        {
            byte[] buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = stream.Read(buf, off, count - off);
                if (n <= 0) throw new IOException("SOCKS5 stream closed prematurely");
                off += n;
            }
            return buf;
        }
    }
}
