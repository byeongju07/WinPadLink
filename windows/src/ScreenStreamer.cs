using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WinPadLinkHost
{
    internal sealed class ScreenStreamer : IDisposable
    {
        private Thread _thread;
        private volatile bool _running;
        private volatile int _monitorIndex = 0;
        private volatile int _targetFps = 30;
        private volatile int _jpegQuality = 65;
        private volatile int _scalePercent = 75;
        private volatile bool _drawCursor = true;
        private volatile int _measuredFps = 0;
        private volatile int _adaptiveQuality = 65;

        private readonly Action<byte[], int, int> _onFrame;
        private readonly Func<bool> _hasClients;
        private readonly Func<int> _getLastSendMs;
        private readonly ImageCodecInfo _jpegEncoder;

        public ScreenStreamer(Func<bool> hasClients, Action<byte[], int, int> onFrame, Func<int> getLastSendMs)
        {
            _hasClients = hasClients;
            _onFrame = onFrame;
            _getLastSendMs = getLastSendMs;
            _jpegEncoder = FindJpegEncoder();
        }

        public int MonitorIndex
        {
            get { return _monitorIndex; }
            set { _monitorIndex = value; }
        }

        public int TargetFps
        {
            get { return _targetFps; }
            set { _targetFps = Math.Max(10, Math.Min(60, value)); }
        }

        public long JpegQuality
        {
            get { return _jpegQuality; }
            set
            {
                int q = (int)Math.Max(30L, Math.Min(92L, value));
                _jpegQuality = q;
                _adaptiveQuality = q;
            }
        }

        public double Scale
        {
            get { return _scalePercent / 100.0; }
            set { _scalePercent = (int)Math.Round(Math.Max(0.40, Math.Min(1.0, value)) * 100.0); }
        }

        public int MeasuredFps
        {
            get { return _measuredFps; }
        }

        public Rectangle GetCurrentMonitorBounds()
        {
            Screen[] screens = Screen.AllScreens;
            if (screens == null || screens.Length == 0)
                return new Rectangle(0, 0, 1920, 1080);
            int idx = _monitorIndex;
            if (idx < 0 || idx >= screens.Length)
                idx = 0;
            return screens[idx].Bounds;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(CaptureLoop);
            _thread.IsBackground = true;
            _thread.Priority = ThreadPriority.AboveNormal;
            _thread.Name = "ScreenStreamerThread";
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            if (_thread != null && _thread.IsAlive)
            {
                _thread.Join(800);
            }
        }

        private void CaptureLoop()
        {
            Bitmap srcBmp = null;
            Bitmap scaledBmp = null;
            Graphics scaledGraphics = null;
            MemoryStream reusableMs = new MemoryStream(262144);
            EncoderParameters ep = new EncoderParameters(1);

            int lastW = 0, lastH = 0, lastOutW = 0, lastOutH = 0;
            int framesThisSec = 0;
            long fpsTick = Environment.TickCount;
            ulong lastFrameHash = 0;
            long lastForcedSendTick = 0;
            int lastCursorX = -1, lastCursorY = -1;

            try
            {
                while (_running)
                {
                    if (_hasClients == null || !_hasClients())
                    {
                        _measuredFps = 0;
                        lastFrameHash = 0;
                        Thread.Sleep(120);
                        continue;
                    }

                    long frameStart = Environment.TickCount;
                    Rectangle bounds = GetCurrentMonitorBounds();
                    int w = Math.Max(64, bounds.Width);
                    int h = Math.Max(64, bounds.Height);
                    double scale = _scalePercent / 100.0;
                    int outW = Math.Max(64, (int)Math.Round(w * scale));
                    int outH = Math.Max(64, (int)Math.Round(h * scale));

                    if (srcBmp == null || w != lastW || h != lastH)
                    {
                        if (srcBmp != null) srcBmp.Dispose();
                        srcBmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                        lastW = w;
                        lastH = h;
                        lastFrameHash = 0;
                    }

                    bool needScale = (outW != w || outH != h);
                    if (needScale && (scaledBmp == null || outW != lastOutW || outH != lastOutH))
                    {
                        if (scaledGraphics != null) { scaledGraphics.Dispose(); scaledGraphics = null; }
                        if (scaledBmp != null) scaledBmp.Dispose();
                        scaledBmp = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
                        scaledGraphics = Graphics.FromImage(scaledBmp);
                        scaledGraphics.InterpolationMode = InterpolationMode.Bilinear;
                        scaledGraphics.CompositingQuality = CompositingQuality.HighSpeed;
                        scaledGraphics.CompositingMode = CompositingMode.SourceCopy;
                        scaledGraphics.SmoothingMode = SmoothingMode.None;
                        scaledGraphics.PixelOffsetMode = PixelOffsetMode.Half;
                        lastOutW = outW;
                        lastOutH = outH;
                        lastFrameHash = 0;
                    }

                    int curX, curY;
                    bool captured = CaptureScreenToBitmap(bounds, srcBmp, _drawCursor, out curX, out curY);
                    if (captured)
                    {
                        Bitmap encodeTarget = srcBmp;
                        if (needScale && scaledBmp != null && scaledGraphics != null)
                        {
                            scaledGraphics.DrawImage(srcBmp, 0, 0, outW, outH);
                            encodeTarget = scaledBmp;
                        }

                        // Fast sampled frame hash: skip duplicate static frames to keep Wi-Fi clear & low-latency
                        ulong frameHash = ComputeFastBitmapHash(encodeTarget);
                        long nowTick = Environment.TickCount;
                        bool cursorMoved = (curX != lastCursorX || curY != lastCursorY);
                        bool periodicKeepalive = (nowTick - lastForcedSendTick >= 600);

                        if (frameHash != lastFrameHash || cursorMoved || periodicKeepalive)
                        {
                            lastFrameHash = frameHash;
                            lastCursorX = curX;
                            lastCursorY = curY;
                            lastForcedSendTick = nowTick;

                            // Adaptive JPEG quality based on recent network send time
                            int baseQ = _jpegQuality;
                            int sendMs = (_getLastSendMs != null) ? _getLastSendMs() : 0;
                            if (sendMs > 45)
                                _adaptiveQuality = Math.Max(34, _adaptiveQuality - 5);
                            else if (sendMs > 25)
                                _adaptiveQuality = Math.Max(42, _adaptiveQuality - 2);
                            else if (sendMs < 12 && _adaptiveQuality < baseQ)
                                _adaptiveQuality = Math.Min(baseQ, _adaptiveQuality + 2);

                            reusableMs.SetLength(0);
                            reusableMs.WriteByte(0x01); // 0x01 = Video JPEG frame
                            ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)_adaptiveQuality);
                            encodeTarget.Save(reusableMs, _jpegEncoder, ep);

                            byte[] packet = reusableMs.ToArray();
                            if (_onFrame != null)
                                _onFrame(packet, w, h);

                            framesThisSec++;
                        }
                    }

                    long now = Environment.TickCount;
                    if (now - fpsTick >= 1000)
                    {
                        _measuredFps = framesThisSec;
                        framesThisSec = 0;
                        fpsTick = now;
                    }

                    int intervalMs = Math.Max(14, 1000 / Math.Max(10, _targetFps));
                    int elapsed = (int)(Environment.TickCount - frameStart);
                    int sleep = intervalMs - elapsed;
                    if (sleep > 1)
                        Thread.Sleep(sleep);
                    else
                        Thread.Sleep(1);
                }
            }
            catch
            {
            }
            finally
            {
                ep.Dispose();
                reusableMs.Dispose();
                if (scaledGraphics != null) scaledGraphics.Dispose();
                if (scaledBmp != null) scaledBmp.Dispose();
                if (srcBmp != null) srcBmp.Dispose();
            }
        }

        private static bool CaptureScreenToBitmap(Rectangle bounds, Bitmap target, bool drawCursor, out int cursorX, out int cursorY)
        {
            cursorX = -1;
            cursorY = -1;
            IntPtr desktopWnd = NativeMethods.GetDesktopWindow();
            IntPtr desktopDc = IntPtr.Zero;
            try
            {
                desktopDc = NativeMethods.GetWindowDC(desktopWnd);
                if (desktopDc == IntPtr.Zero) return false;

                using (Graphics g = Graphics.FromImage(target))
                {
                    IntPtr destDc = g.GetHdc();
                    try
                    {
                        // Use pure SRCCOPY (without CAPTUREBLT) to avoid Windows 10/11 DWM composition stalls & cursor flicker!
                        NativeMethods.BitBlt(
                            destDc, 0, 0, bounds.Width, bounds.Height,
                            desktopDc, bounds.Left, bounds.Top,
                            NativeMethods.SRCCOPY);

                        if (drawCursor)
                        {
                            NativeMethods.CURSORINFO ci = new NativeMethods.CURSORINFO();
                            ci.cbSize = Marshal.SizeOf(typeof(NativeMethods.CURSORINFO));
                            if (NativeMethods.GetCursorInfo(ref ci) && (ci.flags & NativeMethods.CURSOR_SHOWING) != 0)
                            {
                                int cx = ci.ptScreenPos.x - bounds.Left;
                                int cy = ci.ptScreenPos.y - bounds.Top;
                                cursorX = cx;
                                cursorY = cy;
                                NativeMethods.ICONINFO ii;
                                if (NativeMethods.GetIconInfo(ci.hCursor, out ii))
                                {
                                    cx -= ii.xHotspot;
                                    cy -= ii.yHotspot;
                                    if (ii.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmMask);
                                    if (ii.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmColor);
                                }
                                if (cx >= -64 && cy >= -64 && cx <= bounds.Width + 64 && cy <= bounds.Height + 64)
                                {
                                    NativeMethods.DrawIconEx(destDc, cx, cy, ci.hCursor, 0, 0, 0, IntPtr.Zero, NativeMethods.DI_NORMAL);
                                }
                            }
                        }
                    }
                    finally
                    {
                        g.ReleaseHdc(destDc);
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (desktopDc != IntPtr.Zero)
                    NativeMethods.ReleaseDC(desktopWnd, desktopDc);
            }
        }

        private static ulong ComputeFastBitmapHash(Bitmap bmp)
        {
            BitmapData data = null;
            try
            {
                Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                int stride = data.Stride;
                int h = bmp.Height;
                int wBytes = bmp.Width * 3;
                ulong hash = 14695981039346656037UL;

                // Sample ~24 horizontal rows x 32 columns = ~768 points (~0.1ms total)
                int rowStep = Math.Max(1, h / 24);
                int colStep = Math.Max(3, (wBytes / 32) - ((wBytes / 32) % 3));
                byte[] rowBuf = new byte[wBytes];

                for (int y = 0; y < h; y += rowStep)
                {
                    IntPtr rowPtr = new IntPtr(data.Scan0.ToInt64() + (long)y * stride);
                    Marshal.Copy(rowPtr, rowBuf, 0, wBytes);
                    for (int x = 0; x + 2 < wBytes; x += colStep)
                    {
                        uint px = (uint)(rowBuf[x] | (rowBuf[x + 1] << 8) | (rowBuf[x + 2] << 16));
                        hash ^= px;
                        hash *= 1099511628211UL;
                    }
                }
                return hash;
            }
            catch
            {
                return (ulong)Environment.TickCount;
            }
            finally
            {
                if (data != null) bmp.UnlockBits(data);
            }
        }

        private static ImageCodecInfo FindJpegEncoder()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageDecoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (codecs[i].FormatID == ImageFormat.Jpeg.Guid)
                    return codecs[i];
            }
            return null;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
