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

        private readonly Action<byte[], int, int> _onFrame;
        private readonly Func<bool> _hasClients;
        private readonly ImageCodecInfo _jpegEncoder;

        public ScreenStreamer(Func<bool> hasClients, Action<byte[], int, int> onFrame)
        {
            _hasClients = hasClients;
            _onFrame = onFrame;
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
            set { _targetFps = Math.Max(5, Math.Min(60, value)); }
        }

        public long JpegQuality
        {
            get { return _jpegQuality; }
            set { _jpegQuality = (int)Math.Max(25L, Math.Min(95L, value)); }
        }

        public double Scale
        {
            get { return _scalePercent / 100.0; }
            set { _scalePercent = (int)Math.Round(Math.Max(0.35, Math.Min(1.0, value)) * 100.0); }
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
            int lastW = 0, lastH = 0, lastOutW = 0, lastOutH = 0;
            int framesThisSec = 0;
            long fpsTick = Environment.TickCount;

            try
            {
                while (_running)
                {
                    if (_hasClients == null || !_hasClients())
                    {
                        _measuredFps = 0;
                        Thread.Sleep(150);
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
                    }

                    bool needScale = (outW != w || outH != h);
                    if (needScale && (scaledBmp == null || outW != lastOutW || outH != lastOutH))
                    {
                        if (scaledBmp != null) scaledBmp.Dispose();
                        scaledBmp = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
                        lastOutW = outW;
                        lastOutH = outH;
                    }

                    bool captured = CaptureScreenToBitmap(bounds, srcBmp, _drawCursor);
                    if (captured)
                    {
                        Bitmap encodeTarget = srcBmp;
                        if (needScale && scaledBmp != null)
                        {
                            using (Graphics g = Graphics.FromImage(scaledBmp))
                            {
                                g.InterpolationMode = InterpolationMode.Bilinear;
                                g.CompositingQuality = CompositingQuality.HighSpeed;
                                g.SmoothingMode = SmoothingMode.None;
                                g.DrawImage(srcBmp, 0, 0, outW, outH);
                            }
                            encodeTarget = scaledBmp;
                        }

                        using (MemoryStream ms = new MemoryStream(131072))
                        {
                            ms.WriteByte(0x01); // Frame header: 0x01 = Video JPEG frame
                            using (EncoderParameters ep = new EncoderParameters(1))
                            {
                                ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)_jpegQuality);
                                encodeTarget.Save(ms, _jpegEncoder, ep);
                            }
                            byte[] packet = ms.ToArray();
                            if (_onFrame != null)
                                _onFrame(packet, w, h);
                        }

                        framesThisSec++;
                    }

                    long now = Environment.TickCount;
                    if (now - fpsTick >= 1000)
                    {
                        _measuredFps = framesThisSec;
                        framesThisSec = 0;
                        fpsTick = now;
                    }

                    int intervalMs = Math.Max(15, 1000 / Math.Max(5, _targetFps));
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
                if (srcBmp != null) srcBmp.Dispose();
                if (scaledBmp != null) scaledBmp.Dispose();
            }
        }

        private static bool CaptureScreenToBitmap(Rectangle bounds, Bitmap target, bool drawCursor)
        {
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
                        NativeMethods.BitBlt(
                            destDc, 0, 0, bounds.Width, bounds.Height,
                            desktopDc, bounds.Left, bounds.Top,
                            NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT);

                        if (drawCursor)
                        {
                            NativeMethods.CURSORINFO ci = new NativeMethods.CURSORINFO();
                            ci.cbSize = Marshal.SizeOf(typeof(NativeMethods.CURSORINFO));
                            if (NativeMethods.GetCursorInfo(ref ci) && (ci.flags & NativeMethods.CURSOR_SHOWING) != 0)
                            {
                                int cx = ci.ptScreenPos.x - bounds.Left;
                                int cy = ci.ptScreenPos.y - bounds.Top;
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
