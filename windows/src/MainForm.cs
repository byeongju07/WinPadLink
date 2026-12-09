using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WinPadLinkHost
{
    internal sealed class MainForm : Form
    {
        private const int ServerPort = 8765;
        private const int DiscoveryPort = 8766;
        private const int HotkeyIdToggleIos = 9001;

        private readonly WebSocketServer _wsServer;
        private readonly ScreenStreamer _streamer;
        private readonly BleHidServer _bleServer;

        // UI Controls
        private Label _lblIpInfo;
        private Label _lblClientStatus;
        private ComboBox _cmbMonitors;
        private ComboBox _cmbFps;
        private ComboBox _cmbQuality;
        private CheckBox _chkAutoClipboard;
        private Label _lblBleStatus;
        private Label _lblControlModeBanner;
        private Button _btnBleToggle;
        private Button _btnToggleIosControl;
        private ComboBox _cmbEdgeSwitch;
        private TextBox _txtLog;
        private System.Windows.Forms.Timer _uiTimer;

        // Clipboard loop prevention
        private string _lastRemoteClipText = null;
        private long _ignoreClipboardUntilTick = 0;

        // Low-level hooks for BLE HID KVM mode
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _keyboardHook = IntPtr.Zero;
        private NativeMethods.LowLevelProc _mouseProcDelegate;
        private NativeMethods.LowLevelProc _keyboardProcDelegate;
        private volatile bool _iosControlActive = false;
        private volatile bool _recenteringCursor = false;
        private int _anchorX = 500;
        private int _anchorY = 500;
        private int _virtualIosX = 600;
        private bool _ctrlHeld = false;
        private bool _altHeld = false;
        private volatile int _edgeMode = 0; // 0=Off, 1=Left Edge, 2=Right Edge

        public MainForm()
        {
            Text = "WinPadLink Host — Windows ↔ iPhone/iPad 통합 연동";
            Size = new Size(720, 680);
            MinimumSize = new Size(680, 640);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 21, 28);
            ForeColor = Color.FromArgb(230, 234, 242);
            Font = new Font("Malgun Gothic", 9.5f, FontStyle.Regular);

            BuildUi();

            _wsServer = new WebSocketServer(ServerPort, DiscoveryPort);
            _wsServer.GetWebAppHtml = WebClientHtml.GetHtml;
            _wsServer.OnClientConnected = OnWsClientConnected;
            _wsServer.OnClientDisconnected = OnWsClientDisconnected;
            _wsServer.OnTextMessage = OnWsTextMessage;
            _wsServer.OnBinaryMessage = OnWsBinaryMessage;

            _streamer = new ScreenStreamer(
                delegate() { return _wsServer.ClientCount > 0; },
                delegate(byte[] framePacket, int w, int h) { _wsServer.BroadcastVideoFrame(framePacket); }
            );

            _bleServer = new BleHidServer();
            _bleServer.OnStatusChanged = delegate(string status)
            {
                SafeInvoke(delegate
                {
                    _lblBleStatus.Text = "상태: " + status;
                    AppendLog("[BLE] " + status);
                });
            };

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 1000;
            _uiTimer.Tick += OnUiTimerTick;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            RefreshMonitors();
            UpdateNetworkInfo();

            NativeMethods.AddClipboardFormatListener(Handle);
            NativeMethods.RegisterHotKey(Handle, HotkeyIdToggleIos, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, 0x53); // Ctrl+Alt+S

            InstallInputHooks();

            try
            {
                _wsServer.Start();
                _streamer.Start();
                AppendLog(string.Format("서버 시작됨 — 포트 {0} (자동 검색 UDP {1})", ServerPort, DiscoveryPort));
            }
            catch (Exception ex)
            {
                AppendLog("서버 시작 오류: " + ex.Message);
                MessageBox.Show("포트 " + ServerPort + " 바인딩에 실패했습니다:\n" + ex.Message, "WinPadLink 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            _uiTimer.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SetIosControlMode(false);
            UninstallInputHooks();
            NativeMethods.UnregisterHotKey(Handle, HotkeyIdToggleIos);
            NativeMethods.RemoveClipboardFormatListener(Handle);

            _uiTimer.Stop();
            _streamer.Dispose();
            _wsServer.Dispose();
            _bleServer.Dispose();

            base.OnFormClosing(e);
        }

        private void BuildUi()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(16);
            Controls.Add(root);

            int y = 10;

            // 1. Top Connection Card
            GroupBox grpNet = CreateCard("1. 기기 연결 정보 (같은 Wi-Fi 또는 USB 핫스팟)", 10, y, 665, 108);
            _lblIpInfo = new Label();
            _lblIpInfo.Location = new Point(14, 26);
            _lblIpInfo.Size = new Size(635, 44);
            _lblIpInfo.Font = new Font("Malgun Gothic", 10.5f, FontStyle.Bold);
            _lblIpInfo.ForeColor = Color.FromArgb(96, 165, 250);
            grpNet.Controls.Add(_lblIpInfo);

            _lblClientStatus = new Label();
            _lblClientStatus.Location = new Point(14, 74);
            _lblClientStatus.Size = new Size(460, 24);
            _lblClientStatus.ForeColor = Color.FromArgb(167, 243, 208);
            _lblClientStatus.Text = "연결된 iOS 기기: 0대 (대기 중)";
            grpNet.Controls.Add(_lblClientStatus);

            Button btnRefreshIp = CreateButton("IP 새로고침", 535, 68, 115, 28, false);
            btnRefreshIp.Click += delegate { UpdateNetworkInfo(); };
            grpNet.Controls.Add(btnRefreshIp);
            root.Controls.Add(grpNet);
            y += 118;

            // 2. Dual Monitor Card
            GroupBox grpMon = CreateCard("2. 듀얼 모니터 스트리밍 설정", 10, y, 665, 126);
            Label lblMon = CreateLabel("전송할 모니터:", 14, 30, 95);
            grpMon.Controls.Add(lblMon);

            _cmbMonitors = new ComboBox();
            _cmbMonitors.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbMonitors.Location = new Point(112, 27);
            _cmbMonitors.Size = new Size(330, 26);
            _cmbMonitors.BackColor = Color.FromArgb(31, 36, 48);
            _cmbMonitors.ForeColor = Color.White;
            _cmbMonitors.SelectedIndexChanged += delegate
            {
                if (_cmbMonitors.SelectedIndex >= 0 && _streamer != null)
                {
                    _streamer.MonitorIndex = _cmbMonitors.SelectedIndex;
                    BroadcastHostInfo();
                    AppendLog("전송 모니터 변경: " + _cmbMonitors.SelectedItem);
                }
            };
            grpMon.Controls.Add(_cmbMonitors);

            Button btnRefreshMon = CreateButton("모니터 새로고침", 450, 26, 95, 28, false);
            btnRefreshMon.Click += delegate { RefreshMonitors(); BroadcastHostInfo(); };
            grpMon.Controls.Add(btnRefreshMon);

            Button btnExtendGuide = CreateButton("화면 확장 안내", 552, 26, 100, 28, true);
            btnExtendGuide.Click += delegate { ShowVirtualMonitorGuide(); };
            grpMon.Controls.Add(btnExtendGuide);

            Label lblFps = CreateLabel("프레임(FPS):", 14, 74, 95);
            grpMon.Controls.Add(lblFps);

            _cmbFps = new ComboBox();
            _cmbFps.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbFps.Location = new Point(112, 71);
            _cmbFps.Size = new Size(120, 26);
            _cmbFps.BackColor = Color.FromArgb(31, 36, 48);
            _cmbFps.ForeColor = Color.White;
            _cmbFps.Items.AddRange(new object[] { "15 FPS (절전)", "30 FPS (권장)", "60 FPS (초고속)" });
            _cmbFps.SelectedIndex = 1;
            _cmbFps.SelectedIndexChanged += delegate
            {
                if (_streamer == null) return;
                if (_cmbFps.SelectedIndex == 0) _streamer.TargetFps = 15;
                else if (_cmbFps.SelectedIndex == 2) _streamer.TargetFps = 60;
                else _streamer.TargetFps = 30;
            };
            grpMon.Controls.Add(_cmbFps);

            Label lblQual = CreateLabel("화질 / 해상도:", 255, 74, 95);
            grpMon.Controls.Add(lblQual);

            _cmbQuality = new ComboBox();
            _cmbQuality.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbQuality.Location = new Point(352, 71);
            _cmbQuality.Size = new Size(300, 26);
            _cmbQuality.BackColor = Color.FromArgb(31, 36, 48);
            _cmbQuality.ForeColor = Color.White;
            _cmbQuality.Items.AddRange(new object[]
            {
                "빠름 (해상도 60%, 화질 55% — 저지연)",
                "균형 (해상도 75%, 화질 68% — 권장)",
                "선명함 (원본 100%, 화질 82% — 텍스트 작업)"
            });
            _cmbQuality.SelectedIndex = 1;
            _cmbQuality.SelectedIndexChanged += delegate
            {
                if (_streamer == null) return;
                if (_cmbQuality.SelectedIndex == 0) { _streamer.Scale = 0.60; _streamer.JpegQuality = 55L; }
                else if (_cmbQuality.SelectedIndex == 2) { _streamer.Scale = 1.00; _streamer.JpegQuality = 82L; }
                else { _streamer.Scale = 0.75; _streamer.JpegQuality = 68L; }
            };
            grpMon.Controls.Add(_cmbQuality);

            root.Controls.Add(grpMon);
            y += 136;

            // 3. Clipboard Card
            GroupBox grpClip = CreateCard("3. 양방향 클립보드 공유 (텍스트 + 스크린샷/이미지)", 10, y, 665, 72);
            _chkAutoClipboard = new CheckBox();
            _chkAutoClipboard.Text = "Windows에서 복사(Ctrl+C) 시 연결된 iPhone/iPad로 즉시 자동 전송";
            _chkAutoClipboard.Checked = true;
            _chkAutoClipboard.AutoSize = true;
            _chkAutoClipboard.Location = new Point(16, 30);
            grpClip.Controls.Add(_chkAutoClipboard);

            Button btnPushClip = CreateButton("지금 클립보드 전송", 512, 26, 140, 30, false);
            btnPushClip.Click += delegate { PushCurrentWindowsClipboard(true); };
            grpClip.Controls.Add(btnPushClip);
            root.Controls.Add(grpClip);
            y += 82;

            // 4. BLE HID Mouse & Keyboard Sharing Card
            GroupBox grpBle = CreateCard("4. Windows 물리 마우스·키보드로 iPad/iPhone 직접 제어 (BLE HID)", 10, y, 665, 146);
            _lblBleStatus = new Label();
            _lblBleStatus.Location = new Point(14, 26);
            _lblBleStatus.Size = new Size(635, 22);
            _lblBleStatus.ForeColor = Color.FromArgb(253, 224, 71);
            _lblBleStatus.Text = "상태: 비활성 (iPad/iPhone 자체 화면까지 PC 마우스·키보드로 제어하려면 시작하세요)";
            grpBle.Controls.Add(_lblBleStatus);

            _btnBleToggle = CreateButton("BLE 마우스·키보드 켜기", 14, 54, 175, 32, true);
            _btnBleToggle.Click += OnBtnBleToggleClick;
            grpBle.Controls.Add(_btnBleToggle);

            _btnToggleIosControl = CreateButton("iOS로 입력 전환 (Ctrl+Alt+S)", 198, 54, 215, 32, false);
            _btnToggleIosControl.Click += delegate { SetIosControlMode(!_iosControlActive); };
            grpBle.Controls.Add(_btnToggleIosControl);

            Label lblEdge = CreateLabel("화면 끝 자동전환:", 422, 61, 105);
            grpBle.Controls.Add(lblEdge);

            _cmbEdgeSwitch = new ComboBox();
            _cmbEdgeSwitch.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbEdgeSwitch.Location = new Point(528, 57);
            _cmbEdgeSwitch.Size = new Size(124, 26);
            _cmbEdgeSwitch.BackColor = Color.FromArgb(31, 36, 48);
            _cmbEdgeSwitch.ForeColor = Color.White;
            _cmbEdgeSwitch.Items.AddRange(new object[] { "사용 안 함", "왼쪽 화면 끝", "오른쪽 화면 끝" });
            _cmbEdgeSwitch.SelectedIndex = 0;
            _cmbEdgeSwitch.SelectedIndexChanged += delegate { _edgeMode = _cmbEdgeSwitch.SelectedIndex; };
            grpBle.Controls.Add(_cmbEdgeSwitch);

            _lblControlModeBanner = new Label();
            _lblControlModeBanner.Location = new Point(14, 96);
            _lblControlModeBanner.Size = new Size(638, 38);
            _lblControlModeBanner.TextAlign = ContentAlignment.MiddleCenter;
            _lblControlModeBanner.BackColor = Color.FromArgb(31, 36, 48);
            _lblControlModeBanner.ForeColor = Color.FromArgb(156, 163, 175);
            _lblControlModeBanner.Text = "현재 입력 대상: Windows 노트북  |  단축키 [Ctrl + Alt + S] 로 언제든 Windows ↔ iOS 전환";
            grpBle.Controls.Add(_lblControlModeBanner);

            root.Controls.Add(grpBle);
            y += 156;

            // 5. Log Box
            _txtLog = new TextBox();
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.Location = new Point(10, y);
            _txtLog.Size = new Size(665, 118);
            _txtLog.BackColor = Color.FromArgb(12, 14, 20);
            _txtLog.ForeColor = Color.FromArgb(156, 163, 175);
            _txtLog.BorderStyle = BorderStyle.FixedSingle;
            _txtLog.Font = new Font("Consolas", 9.0f);
            root.Controls.Add(_txtLog);
        }

        private GroupBox CreateCard(string title, int x, int y, int w, int h)
        {
            GroupBox g = new GroupBox();
            g.Text = " " + title + " ";
            g.Location = new Point(x, y);
            g.Size = new Size(w, h);
            g.ForeColor = Color.FromArgb(209, 213, 219);
            return g;
        }

        private Label CreateLabel(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(w, 22);
            l.ForeColor = Color.FromArgb(209, 213, 219);
            return l;
        }

        private Button CreateButton(string text, int x, int y, int w, int h, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = primary ? Color.FromArgb(96, 165, 250) : Color.FromArgb(75, 85, 99);
            b.BackColor = primary ? Color.FromArgb(37, 99, 235) : Color.FromArgb(38, 43, 56);
            b.ForeColor = Color.White;
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void RefreshMonitors()
        {
            int prev = _cmbMonitors.SelectedIndex;
            _cmbMonitors.Items.Clear();
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                Screen s = screens[i];
                string tag = s.Primary ? "주 모니터" : "확장/보조 모니터";
                _cmbMonitors.Items.Add(string.Format("모니터 {0} ({1}) — {2}x{3}", i + 1, tag, s.Bounds.Width, s.Bounds.Height));
            }
            if (_cmbMonitors.Items.Count > 0)
            {
                if (prev >= 0 && prev < _cmbMonitors.Items.Count)
                    _cmbMonitors.SelectedIndex = prev;
                else
                    _cmbMonitors.SelectedIndex = _cmbMonitors.Items.Count > 1 ? 1 : 0; // Default to secondary extended display if present!
            }
        }

        private void UpdateNetworkInfo()
        {
            List<string> ips = GetLocalIPv4Addresses();
            string ipList = ips.Count > 0 ? string.Join("  /  ", ips.ToArray()) : "네트워크 연결 확인 필요";
            _lblIpInfo.Text = string.Format("PC 이름: {0}   |   포트: {1}\r\niOS 앱 연결 주소: {2}", Environment.MachineName, ServerPort, ipList);
        }

        private static List<string> GetLocalIPv4Addresses()
        {
            List<string> list = new List<string>();
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    IPInterfaceProperties props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string ip = addr.Address.ToString();
                            if (!ip.StartsWith("169.254."))
                                list.Add(ip);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private void OnUiTimerTick(object sender, EventArgs e)
        {
            int clients = _wsServer.ClientCount;
            int fps = _streamer.MeasuredFps;
            _lblClientStatus.Text = clients > 0
                ? string.Format("연결된 iOS 기기: {0}대   |   실시간 스트리밍: {1} FPS", clients, fps)
                : "연결된 iOS 기기: 0대 (iPhone/iPad 앱에서 이 PC를 선택하세요)";
        }

        private async void OnBtnBleToggleClick(object sender, EventArgs e)
        {
            _btnBleToggle.Enabled = false;
            try
            {
                if (!_bleServer.IsAdvertising)
                {
                    string err = await _bleServer.StartAsync();
                    if (err != null)
                    {
                        AppendLog("[BLE 오류] " + err);
                        MessageBox.Show(err, "BLE HID 알림", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else
                    {
                        _btnBleToggle.Text = "BLE 마우스·키보드 끄기";
                        _btnBleToggle.BackColor = Color.FromArgb(185, 28, 28);
                    }
                }
                else
                {
                    SetIosControlMode(false);
                    _bleServer.Stop();
                    _btnBleToggle.Text = "BLE 마우스·키보드 켜기";
                    _btnBleToggle.BackColor = Color.FromArgb(37, 99, 235);
                }
            }
            finally
            {
                _btnBleToggle.Enabled = true;
            }
        }

        private void SetIosControlMode(bool active)
        {
            if (active && !_bleServer.IsAdvertising)
            {
                AppendLog("[알림] 먼저 'BLE 마우스·키보드 켜기'를 누르고 iOS 블루투스에서 이 PC를 연결해 주세요.");
                return;
            }

            if (_iosControlActive == active) return;
            _iosControlActive = active;

            if (active)
            {
                Rectangle primary = Screen.PrimaryScreen.Bounds;
                _anchorX = primary.Left + primary.Width / 2;
                _anchorY = primary.Top + primary.Height / 2;
                _virtualIosX = (_edgeMode == 1) ? 1150 : (_edgeMode == 2 ? 50 : 600);
                _recenteringCursor = true;
                NativeMethods.SetCursorPos(_anchorX, _anchorY);
                _recenteringCursor = false;
            }
            else
            {
                _bleServer.ReleaseAllInputs();
                if (_edgeMode == 1)
                {
                    int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                    _recenteringCursor = true;
                    NativeMethods.SetCursorPos(vx + 20, _anchorY);
                    _recenteringCursor = false;
                }
                else if (_edgeMode == 2)
                {
                    int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                    int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                    _recenteringCursor = true;
                    NativeMethods.SetCursorPos(vx + vw - 25, _anchorY);
                    _recenteringCursor = false;
                }
            }

            SafeInvoke(delegate
            {
                if (_iosControlActive)
                {
                    _lblControlModeBanner.BackColor = Color.FromArgb(22, 101, 52);
                    _lblControlModeBanner.ForeColor = Color.White;
                    _lblControlModeBanner.Text = "★ 현재 입력 대상: iPad / iPhone (BLE 전송 중)  —  복귀: [Ctrl + Alt + S] 또는 반대쪽 화면 끝 이동";
                    AppendLog("입력 대상 전환 -> iPad/iPhone (BLE HID)");
                }
                else
                {
                    _lblControlModeBanner.BackColor = Color.FromArgb(31, 36, 48);
                    _lblControlModeBanner.ForeColor = Color.FromArgb(156, 163, 175);
                    _lblControlModeBanner.Text = "현재 입력 대상: Windows 노트북  |  단축키 [Ctrl + Alt + S] 로 언제든 Windows ↔ iOS 전환";
                    AppendLog("입력 대상 복귀 -> Windows 노트북");
                }
            });
        }

        private void InstallInputHooks()
        {
            _mouseProcDelegate = MouseHookCallback;
            _keyboardProcDelegate = KeyboardHookCallback;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = NativeMethods.GetModuleHandle(curModule.ModuleName);
                _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProcDelegate, hMod, 0);
                _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardProcDelegate, hMod, 0);
            }
        }

        private void UninstallInputHooks()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                NativeMethods.MSLLHOOKSTRUCT info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));

                if (!_iosControlActive)
                {
                    if (msg == NativeMethods.WM_MOUSEMOVE && _edgeMode != 0 && _bleServer.IsAdvertising && _bleServer.SubscribedCount > 0)
                    {
                        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                        int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                        if (_edgeMode == 1 && info.pt.x <= vx + 1)
                        {
                            BeginInvoke((MethodInvoker)delegate { SetIosControlMode(true); });
                        }
                        else if (_edgeMode == 2 && info.pt.x >= vx + vw - 2)
                        {
                            BeginInvoke((MethodInvoker)delegate { SetIosControlMode(true); });
                        }
                    }
                    return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                // Active BLE iOS Control Mode: capture & forward!
                if (msg == NativeMethods.WM_MOUSEMOVE)
                {
                    if (_recenteringCursor)
                        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                    int dx = info.pt.x - _anchorX;
                    int dy = info.pt.y - _anchorY;
                    if (dx != 0 || dy != 0)
                    {
                        _bleServer.HandleWindowsMouseMove(dx, dy);
                        _virtualIosX += dx;

                        if ((_edgeMode == 1 && _virtualIosX > 1200) || (_edgeMode == 2 && _virtualIosX < 0))
                        {
                            BeginInvoke((MethodInvoker)delegate { SetIosControlMode(false); });
                            return (IntPtr)1;
                        }
                        _virtualIosX = Math.Max(0, Math.Min(1200, _virtualIosX));

                        _recenteringCursor = true;
                        NativeMethods.SetCursorPos(_anchorX, _anchorY);
                        _recenteringCursor = false;
                    }
                    return (IntPtr)1;
                }
                else if (msg == NativeMethods.WM_LBUTTONDOWN) { _bleServer.HandleWindowsMouseButton(1, true); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_LBUTTONUP) { _bleServer.HandleWindowsMouseButton(1, false); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_RBUTTONDOWN) { _bleServer.HandleWindowsMouseButton(2, true); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_RBUTTONUP) { _bleServer.HandleWindowsMouseButton(2, false); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_MBUTTONDOWN) { _bleServer.HandleWindowsMouseButton(4, true); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_MBUTTONUP) { _bleServer.HandleWindowsMouseButton(4, false); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_MOUSEWHEEL)
                {
                    short wheel = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                    _bleServer.HandleWindowsMouseWheel(wheel);
                    return (IntPtr)1;
                }
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool down = (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN);
                bool up = (msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP);
                NativeMethods.KBDLLHOOKSTRUCT kb = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));

                if (kb.vkCode == 0xA2 || kb.vkCode == 0xA3 || kb.vkCode == 0x11) _ctrlHeld = down;
                if (kb.vkCode == 0xA4 || kb.vkCode == 0xA5 || kb.vkCode == 0x12) _altHeld = down;

                if (_iosControlActive)
                {
                    // Allow Ctrl+Alt+S to exit iOS Control Mode cleanly!
                    if (down && _ctrlHeld && _altHeld && kb.vkCode == 0x53)
                    {
                        BeginInvoke((MethodInvoker)delegate { SetIosControlMode(false); });
                        return (IntPtr)1;
                    }

                    if (down || up)
                    {
                        _bleServer.HandleWindowsKey(kb.vkCode, down);
                    }
                    return (IntPtr)1;
                }
            }
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyIdToggleIos)
            {
                SetIosControlMode(!_iosControlActive);
                return;
            }
            if (m.Msg == NativeMethods.WM_CLIPBOARDUPDATE)
            {
                if (_chkAutoClipboard != null && _chkAutoClipboard.Checked && _wsServer != null && _wsServer.ClientCount > 0)
                {
                    if (Environment.TickCount > _ignoreClipboardUntilTick)
                    {
                        PushCurrentWindowsClipboard(false);
                    }
                }
                return;
            }
            base.WndProc(ref m);
        }

        private void PushCurrentWindowsClipboard(bool manual)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (!manual && text == _lastRemoteClipText) return;
                        Dictionary<string, object> msg = new Dictionary<string, object>();
                        msg["type"] = "clipboard_text";
                        msg["text"] = text;
                        _wsServer.BroadcastText(JsonHelper.Serialize(msg));
                        AppendLog(string.Format("[클립보드 → iOS] 텍스트 전송 ({0}자)", text.Length));
                        return;
                    }
                }

                if (Clipboard.ContainsImage())
                {
                    using (Image img = Clipboard.GetImage())
                    {
                        if (img != null)
                        {
                            using (MemoryStream ms = new MemoryStream())
                            {
                                ms.WriteByte(0x02); // 0x02 = Clipboard PNG image
                                img.Save(ms, ImageFormat.Png);
                                byte[] packet = ms.ToArray();
                                _wsServer.BroadcastBinaryReliable(packet);
                                AppendLog(string.Format("[클립보드 → iOS] 이미지 전송 ({0}x{1}, {2} KB)", img.Width, img.Height, packet.Length / 1024));
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (manual) AppendLog("[클립보드 읽기 실패] " + ex.Message);
            }
        }

        private void OnWsClientConnected(WsClient client)
        {
            SafeInvoke(delegate
            {
                AppendLog("iOS 기기 연결됨: " + client.RemoteAddress);
                BroadcastHostInfo();
            });
        }

        private void OnWsClientDisconnected(WsClient client)
        {
            SafeInvoke(delegate
            {
                AppendLog("iOS 기기 연결 해제됨: " + client.RemoteAddress);
            });
        }

        private void BroadcastHostInfo()
        {
            Screen[] screens = Screen.AllScreens;
            List<Dictionary<string, object>> monList = new List<Dictionary<string, object>>();
            for (int i = 0; i < screens.Length; i++)
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["index"] = i;
                m["name"] = string.Format("모니터 {0}{1} ({2}x{3})", i + 1, screens[i].Primary ? " - 주 화면" : " - 확장", screens[i].Bounds.Width, screens[i].Bounds.Height);
                m["width"] = screens[i].Bounds.Width;
                m["height"] = screens[i].Bounds.Height;
                m["primary"] = screens[i].Primary;
                monList.Add(m);
            }

            Rectangle cur = _streamer.GetCurrentMonitorBounds();
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["type"] = "host_info";
            info["pcName"] = Environment.MachineName;
            info["activeMonitor"] = _streamer.MonitorIndex;
            info["width"] = cur.Width;
            info["height"] = cur.Height;
            info["monitors"] = monList;
            _wsServer.BroadcastText(JsonHelper.Serialize(info));
        }

        private void OnWsTextMessage(WsClient client, string json)
        {
            Dictionary<string, object> msg = JsonHelper.Parse(json);
            if (msg == null) return;

            string type = JsonHelper.GetString(msg, "type", "");
            if (type == "mouse_abs")
            {
                double x = JsonHelper.GetDouble(msg, "x", 0.5);
                double y = JsonHelper.GetDouble(msg, "y", 0.5);
                InputInjector.MoveAbsoluteOnMonitor(_streamer.GetCurrentMonitorBounds(), x, y);
            }
            else if (type == "mouse_rel")
            {
                int dx = JsonHelper.GetInt(msg, "dx", 0);
                int dy = JsonHelper.GetInt(msg, "dy", 0);
                InputInjector.MoveRelative(dx, dy);
            }
            else if (type == "mouse_btn")
            {
                string button = JsonHelper.GetString(msg, "button", "left");
                string action = JsonHelper.GetString(msg, "action", "click");
                InputInjector.MouseButton(button, action);
            }
            else if (type == "mouse_wheel")
            {
                int dy = JsonHelper.GetInt(msg, "dy", 0);
                int dx = JsonHelper.GetInt(msg, "dx", 0);
                InputInjector.MouseScroll(dy, dx);
            }
            else if (type == "key_text")
            {
                string text = JsonHelper.GetString(msg, "text", "");
                InputInjector.TypeUnicodeText(text);
            }
            else if (type == "key_vk")
            {
                int vk = JsonHelper.GetInt(msg, "vk", 0);
                string action = JsonHelper.GetString(msg, "action", "tap");
                if (vk > 0)
                    InputInjector.SendVirtualKey((ushort)vk, action);
            }
            else if (type == "key_combo")
            {
                string combo = JsonHelper.GetString(msg, "combo", "");
                HandleNamedCombo(combo);
            }
            else if (type == "clipboard_text")
            {
                string text = JsonHelper.GetString(msg, "text", "");
                if (!string.IsNullOrEmpty(text))
                {
                    SafeInvoke(delegate
                    {
                        try
                        {
                            _lastRemoteClipText = text;
                            _ignoreClipboardUntilTick = Environment.TickCount + 1200;
                            Clipboard.SetText(text);
                            AppendLog(string.Format("[iOS → 클립보드] 텍스트 수신 ({0}자)", text.Length));
                        }
                        catch (Exception ex)
                        {
                            AppendLog("[클립보드 저장 실패] " + ex.Message);
                        }
                    });
                }
            }
            else if (type == "select_monitor")
            {
                int idx = JsonHelper.GetInt(msg, "index", 0);
                SafeInvoke(delegate
                {
                    RefreshMonitors();
                    if (idx >= 0 && idx < _cmbMonitors.Items.Count)
                        _cmbMonitors.SelectedIndex = idx;
                });
            }
            else if (type == "set_stream_preset")
            {
                int preset = JsonHelper.GetInt(msg, "preset", 1);
                SafeInvoke(delegate
                {
                    if (preset >= 0 && preset < _cmbQuality.Items.Count)
                        _cmbQuality.SelectedIndex = preset;
                });
            }
            else if (type == "ping")
            {
                Dictionary<string, object> pong = new Dictionary<string, object>();
                pong["type"] = "pong";
                pong["ts"] = JsonHelper.GetDouble(msg, "ts", 0);
                client.SendText(JsonHelper.Serialize(pong));
            }
        }

        private void OnWsBinaryMessage(WsClient client, byte[] data)
        {
            if (data == null || data.Length <= 1) return;
            if (data[0] == 0x02) // Clipboard image from iOS
            {
                SafeInvoke(delegate
                {
                    try
                    {
                        using (MemoryStream ms = new MemoryStream(data, 1, data.Length - 1))
                        using (Image img = Image.FromStream(ms))
                        {
                            _ignoreClipboardUntilTick = Environment.TickCount + 1500;
                            Clipboard.SetImage(new Bitmap(img));
                            AppendLog(string.Format("[iOS → 클립보드] 이미지 수신 ({0}x{1})", img.Width, img.Height));
                        }
                    }
                    catch (Exception ex)
                    {
                        AppendLog("[이미지 클립보드 오류] " + ex.Message);
                    }
                });
            }
        }

        private static void HandleNamedCombo(string combo)
        {
            switch (combo)
            {
                case "copy": InputInjector.SendCombo(new ushort[] { 0x11 }, (ushort)'C'); break;
                case "paste": InputInjector.SendCombo(new ushort[] { 0x11 }, (ushort)'V'); break;
                case "cut": InputInjector.SendCombo(new ushort[] { 0x11 }, (ushort)'X'); break;
                case "undo": InputInjector.SendCombo(new ushort[] { 0x11 }, (ushort)'Z'); break;
                case "select_all": InputInjector.SendCombo(new ushort[] { 0x11 }, (ushort)'A'); break;
                case "alt_tab": InputInjector.SendCombo(new ushort[] { 0x12 }, 0x09); break;
                case "win_d": InputInjector.SendCombo(new ushort[] { 0x5B }, (ushort)'D'); break;
                case "task_view": InputInjector.SendCombo(new ushort[] { 0x5B }, 0x09); break;
            }
        }

        private void ShowVirtualMonitorGuide()
        {
            string msg =
                "노트북에 물리 모니터가 1개뿐일 때 화면 '복제'가 아닌 진짜 '확장(보조 모니터)'으로 쓰려면 Windows에 가상 디스플레이가 있어야 합니다.\n\n" +
                "1) 오픈소스 'Virtual-Display-Driver (VDD)' 또는 'usbmmidd'를 설치하면 Windows에 가상 모니터 2번이 생성됩니다.\n" +
                "2) Windows 디스플레이 설정에서 [디스플레이 확장]으로 설정한 뒤,\n" +
                "3) 이 프로그램의 [모니터 새로고침]을 누르고 '모니터 2 (확장/보조 모니터)'를 선택하면 아이패드/아이폰이 독립된 확장 모니터로 동작합니다!\n\n" +
                "지금 Windows 디스플레이 설정 창을 여시겠습니까?";
            if (MessageBox.Show(msg, "듀얼 모니터 화면 확장 안내", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                try { Process.Start("ms-settings:display"); } catch { }
            }
        }

        private void AppendLog(string line)
        {
            if (_txtLog == null || _txtLog.IsDisposed) return;
            string stamped = string.Format("[{0}] {1}\r\n", DateTime.Now.ToString("HH:mm:ss"), line);
            _txtLog.AppendText(stamped);
        }

        private void SafeInvoke(MethodInvoker action)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(action); } catch { }
            }
            else
            {
                action();
            }
        }
    }
}
