using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WinPadLinkHost
{
    internal sealed class WsClient
    {
        public readonly string Id;
        public readonly string RemoteAddress;
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly object _writeLock = new object();
        private int _videoSending = 0;
        private volatile int _lastSendMs = 0;
        public volatile bool Connected = true;

        public WsClient(TcpClient tcp)
        {
            _tcp = tcp;
            _tcp.NoDelay = true;
            _tcp.SendBufferSize = 524288;
            _tcp.ReceiveBufferSize = 262144;
            _tcp.SendTimeout = 2500;
            try
            {
                _tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            }
            catch { }

            _stream = tcp.GetStream();
            Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            EndPoint ep = tcp.Client.RemoteEndPoint;
            RemoteAddress = ep != null ? ep.ToString() : "unknown";
        }

        public NetworkStream Stream { get { return _stream; } }
        public int LastSendMs { get { return _lastSendMs; } }

        public void SendText(string json)
        {
            if (!Connected) return;
            byte[] payload = Encoding.UTF8.GetBytes(json);
            SendFrame(0x81, payload, false);
        }

        public void SendBinaryReliable(byte[] data)
        {
            if (!Connected) return;
            SendFrame(0x82, data, false);
        }

        public void TrySendVideoFrame(byte[] framePacket)
        {
            if (!Connected) return;
            if (Interlocked.CompareExchange(ref _videoSending, 1, 0) != 0)
                return; // Drop frame immediately if previous frame is still transmitting

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    SendFrame(0x82, framePacket, true);
                }
                finally
                {
                    Interlocked.Exchange(ref _videoSending, 0);
                }
            });
        }

        public void SendPong(byte[] payload)
        {
            if (!Connected) return;
            SendFrame(0x8A, payload ?? new byte[0], false);
        }

        private void SendFrame(byte opcodeWithFin, byte[] payload, bool measureDuration)
        {
            if (!Connected) return;
            try
            {
                int len = payload.Length;
                int headerLen;
                if (len <= 125) headerLen = 2;
                else if (len <= 65535) headerLen = 4;
                else headerLen = 10;

                // Single contiguous buffer write avoids TCP split-packet latency!
                byte[] frame = new byte[headerLen + len];
                frame[0] = opcodeWithFin;
                if (len <= 125)
                {
                    frame[1] = (byte)len;
                }
                else if (len <= 65535)
                {
                    frame[1] = 126;
                    frame[2] = (byte)((len >> 8) & 0xFF);
                    frame[3] = (byte)(len & 0xFF);
                }
                else
                {
                    frame[1] = 127;
                    long l = len;
                    for (int i = 0; i < 8; i++)
                    {
                        frame[9 - i] = (byte)(l & 0xFF);
                        l >>= 8;
                    }
                }

                if (len > 0)
                    Buffer.BlockCopy(payload, 0, frame, headerLen, len);

                long startTick = Environment.TickCount;
                lock (_writeLock)
                {
                    if (!Connected) return;
                    _stream.Write(frame, 0, frame.Length);
                }
                if (measureDuration)
                {
                    int dt = (int)(Environment.TickCount - startTick);
                    _lastSendMs = dt < 0 ? 0 : dt;
                }
            }
            catch
            {
                Close();
            }
        }

        public void Close()
        {
            if (!Connected) return;
            Connected = false;
            try { _stream.Close(); } catch { }
            try { _tcp.Close(); } catch { }
        }
    }

    internal sealed class WebSocketServer : IDisposable
    {
        private readonly int _port;
        private readonly int _discoveryPort;
        private TcpListener _listener;
        private UdpClient _udpServer;
        private volatile bool _running;

        private readonly object _clientsLock = new object();
        private readonly List<WsClient> _clients = new List<WsClient>();

        public Action<WsClient> OnClientConnected;
        public Action<WsClient> OnClientDisconnected;
        public Action<WsClient, string> OnTextMessage;
        public Action<WsClient, byte[]> OnBinaryMessage;
        public Func<string> GetWebAppHtml;

        public WebSocketServer(int port, int discoveryPort)
        {
            _port = port;
            _discoveryPort = discoveryPort;
        }

        public int ClientCount
        {
            get
            {
                lock (_clientsLock) { return _clients.Count; }
            }
        }

        public int MaxClientSendMs
        {
            get
            {
                int maxMs = 0;
                lock (_clientsLock)
                {
                    for (int i = 0; i < _clients.Count; i++)
                    {
                        if (_clients[i].LastSendMs > maxMs)
                            maxMs = _clients[i].LastSendMs;
                    }
                }
                return maxMs;
            }
        }

        public void Start()
        {
            if (_running) return;
            _running = true;

            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();

            Thread acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Start();

            Thread udpThread = new Thread(UdpDiscoveryLoop);
            udpThread.IsBackground = true;
            udpThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            try { if (_udpServer != null) _udpServer.Close(); } catch { }

            WsClient[] snapshot;
            lock (_clientsLock)
            {
                snapshot = _clients.ToArray();
                _clients.Clear();
            }
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i].Close();
        }

        public void BroadcastText(string json)
        {
            WsClient[] snapshot = GetClientsSnapshot();
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i].SendText(json);
        }

        public void BroadcastBinaryReliable(byte[] data)
        {
            WsClient[] snapshot = GetClientsSnapshot();
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i].SendBinaryReliable(data);
        }

        public void BroadcastVideoFrame(byte[] packet)
        {
            WsClient[] snapshot = GetClientsSnapshot();
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i].TrySendVideoFrame(packet);
        }

        private WsClient[] GetClientsSnapshot()
        {
            lock (_clientsLock)
            {
                return _clients.ToArray();
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient tcp = _listener.AcceptTcpClient();
                    Thread t = new Thread(delegate() { HandleConnection(tcp); });
                    t.IsBackground = true;
                    t.Start();
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void UdpDiscoveryLoop()
        {
            try
            {
                _udpServer = new UdpClient(_discoveryPort);
                _udpServer.EnableBroadcast = true;
                IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);

                while (_running)
                {
                    byte[] data = _udpServer.Receive(ref remote);
                    string msg = Encoding.UTF8.GetString(data).Trim();
                    if (msg.StartsWith("WINPADLINK_DISCOVER"))
                    {
                        string reply = string.Format("WINPADLINK_HOST|{0}|{1}", Environment.MachineName, _port);
                        byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
                        _udpServer.Send(replyBytes, replyBytes.Length, remote);
                    }
                }
            }
            catch
            {
            }
        }

        private void HandleConnection(TcpClient tcp)
        {
            WsClient wsClient = null;
            try
            {
                NetworkStream stream = tcp.GetStream();
                string headerText = ReadHttpHeaders(stream);
                if (string.IsNullOrEmpty(headerText))
                {
                    tcp.Close();
                    return;
                }

                string wsKey = ExtractHeader(headerText, "Sec-WebSocket-Key");
                if (!string.IsNullOrEmpty(wsKey))
                {
                    string acceptKey = ComputeWebSocketAccept(wsKey);
                    string response =
                        "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        "Sec-WebSocket-Accept: " + acceptKey + "\r\n\r\n";
                    byte[] respBytes = Encoding.ASCII.GetBytes(response);
                    stream.Write(respBytes, 0, respBytes.Length);
                    stream.Flush();

                    wsClient = new WsClient(tcp);
                    lock (_clientsLock) { _clients.Add(wsClient); }
                    if (OnClientConnected != null) OnClientConnected(wsClient);

                    ReadWebSocketLoop(wsClient);
                }
                else
                {
                    string html = GetWebAppHtml != null ? GetWebAppHtml() : "<html><body>WinPadLink Host Running</body></html>";
                    byte[] body = Encoding.UTF8.GetBytes(html);
                    string httpResp =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: text/html; charset=utf-8\r\n" +
                        "Content-Length: " + body.Length + "\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] headBytes = Encoding.ASCII.GetBytes(httpResp);
                    stream.Write(headBytes, 0, headBytes.Length);
                    stream.Write(body, 0, body.Length);
                    stream.Flush();
                    tcp.Close();
                }
            }
            catch
            {
            }
            finally
            {
                if (wsClient != null)
                {
                    wsClient.Close();
                    bool removed;
                    lock (_clientsLock) { removed = _clients.Remove(wsClient); }
                    if (removed && OnClientDisconnected != null)
                        OnClientDisconnected(wsClient);
                }
                else
                {
                    try { tcp.Close(); } catch { }
                }
            }
        }

        private void ReadWebSocketLoop(WsClient client)
        {
            NetworkStream s = client.Stream;
            MemoryStream fragBuffer = null;
            int fragOpcode = 0;

            while (_running && client.Connected)
            {
                int b0 = s.ReadByte();
                if (b0 < 0) break;
                int b1 = s.ReadByte();
                if (b1 < 0) break;

                bool fin = (b0 & 0x80) != 0;
                int opcode = b0 & 0x0F;
                bool masked = (b1 & 0x80) != 0;
                long payloadLen = b1 & 0x7F;

                if (payloadLen == 126)
                {
                    byte[] ext = ReadExact(s, 2);
                    payloadLen = ((ext[0] << 8) | ext[1]);
                }
                else if (payloadLen == 127)
                {
                    byte[] ext = ReadExact(s, 8);
                    payloadLen = 0;
                    for (int i = 0; i < 8; i++)
                        payloadLen = (payloadLen << 8) | ext[i];
                }

                if (payloadLen < 0 || payloadLen > 32 * 1024 * 1024)
                    break;

                byte[] maskKey = masked ? ReadExact(s, 4) : null;
                byte[] payload = payloadLen > 0 ? ReadExact(s, (int)payloadLen) : new byte[0];

                if (masked && maskKey != null)
                {
                    for (int i = 0; i < payload.Length; i++)
                        payload[i] = (byte)(payload[i] ^ maskKey[i & 3]);
                }

                if (opcode == 0x8) break;
                else if (opcode == 0x9) { client.SendPong(payload); continue; }
                else if (opcode == 0xA) continue;

                if (opcode != 0)
                {
                    if (!fin)
                    {
                        fragOpcode = opcode;
                        fragBuffer = new MemoryStream();
                        fragBuffer.Write(payload, 0, payload.Length);
                        continue;
                    }
                    DispatchMessage(client, opcode, payload);
                }
                else if (fragBuffer != null)
                {
                    fragBuffer.Write(payload, 0, payload.Length);
                    if (fin)
                    {
                        byte[] full = fragBuffer.ToArray();
                        fragBuffer.Dispose();
                        fragBuffer = null;
                        DispatchMessage(client, fragOpcode, full);
                    }
                }
            }
        }

        private void DispatchMessage(WsClient client, int opcode, byte[] payload)
        {
            if (opcode == 0x1)
            {
                string text = Encoding.UTF8.GetString(payload);
                if (OnTextMessage != null)
                    OnTextMessage(client, text);
            }
            else if (opcode == 0x2)
            {
                if (OnBinaryMessage != null)
                    OnBinaryMessage(client, payload);
            }
        }

        private static byte[] ReadExact(NetworkStream s, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int r = s.Read(buf, offset, count - offset);
                if (r <= 0) throw new EndOfStreamException();
                offset += r;
            }
            return buf;
        }

        private static string ReadHttpHeaders(NetworkStream s)
        {
            MemoryStream ms = new MemoryStream();
            int state = 0;
            while (ms.Length < 16384)
            {
                int b = s.ReadByte();
                if (b < 0) break;
                ms.WriteByte((byte)b);
                if (state == 0 && b == '\r') state = 1;
                else if (state == 1 && b == '\n') state = 2;
                else if (state == 2 && b == '\r') state = 3;
                else if (state == 3 && b == '\n') break;
                else state = (b == '\r') ? 1 : 0;
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        private static string ExtractHeader(string headers, string name)
        {
            string[] lines = headers.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            string prefix = name + ":";
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return lines[i].Substring(prefix.Length).Trim();
            }
            return null;
        }

        private static string ComputeWebSocketAccept(string key)
        {
            string merged = key.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(merged));
                return Convert.ToBase64String(hash);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
