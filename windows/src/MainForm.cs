using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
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
        private readonly ControlOverlayForm _overlayForm;

        // UI Controls
        private Label _lblIpInfo;
        private Label _lblClientStatus;
        private Label _lblBleStatus;
        private Label _lblControlModeBanner;
        private Button _btnBleToggle;
        private Button _btnToggleIosControl;
        private ComboBox _cmbEdgeSwitch;
        private CheckBox _chkCtrlToCmd;
        private ComboBox _cmbHangulKey;
        private TextBox _txtDirectSend;
        private ComboBox _cmbMonitors;
        private ComboBox _cmbFps;
        private ComboBox _cmbQuality;
        private CheckBox _chkAutoClipboard;
        private TextBox _txtLog;
        private System.Windows.Forms.Timer _uiTimer;

        // Clipboard loop prevention
        private string _lastRemoteClipText = null;
        private long _ignoreClipboardUntilTick = 0;

        // Low-level hooks for Laptop -> Phone/Pad Mouse & Keyboard forwarding
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _keyboardHook = IntPtr.Zero;
        private NativeMethods.LowLevelProc _mouseProcDelegate;
        private NativeMethods.LowLevelProc _keyboardProcDelegate;
        private volatile bool _iosControlActive = false;
        private volatile bool _recenteringCursor = false;
        private int _anchorX = 500;
        private int _anchorY = 500;
        private int _virtualIosX = 500;
        private int _virtualIosY = 400;
        private bool _ctrlHeld = false;
        private bool _altHeld = false;
        private bool _shiftHeld = false;
        private bool _winHeld = false;
        private long _lastWsMouseTick = 0;

        // Edge mode: 0=Off (Hotkey only), 1=Right Edge, 2=Left Edge, 3=Bottom Edge, 4=Top Edge
        private volatile int _edgeMode = 1;

        public MainForm()
        {
            Text = "WinPadLink Host v" + AppVersion.Current + " — 노트북 키보드·마우스·클립보드·듀얼모니터 공유";
            Size = new Size(740, 760);
            MinimumSize = new Size(700, 720);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 21, 28);
            ForeColor = Color.FromArgb(230, 234, 242);
            Font = new Font("Malgun Gothic", 9.5f, FontStyle.Regular);

            _overlayForm = new ControlOverlayForm();

            BuildUi();

            _wsServer = new WebSocketServer(ServerPort, DiscoveryPort);
            _wsServer.GetWebAppHtml = WebClientHtml.GetHtml;
            _wsServer.OnClientConnected = OnWsClientConnected;
            _wsServer.OnClientDisconnected = OnWsClientDisconnected;
            _wsServer.OnTextMessage = OnWsTextMessage;
            _wsServer.OnBinaryMessage = OnWsBinaryMessage;

            _streamer = new ScreenStreamer(
                delegate() { return _wsServer.ClientCount > 0; },
                delegate(byte[] framePacket, int w, int h) { _wsServer.BroadcastVideoFrame(framePacket); },
                delegate() { return _wsServer.MaxClientSendMs; }
            );

            _bleServer = new BleHidServer();
            _bleServer.OnStatusChanged = delegate(string status)
            {
                SafeInvoke(delegate
                {
                    _lblBleStatus.Text = "BLE 상태: " + status;
                    AppendLog("[BLE] " + status);
                });
            };

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 1000;
            _uiTimer.Tick += OnUiTimerTick;
        }

        protected override async void OnLoad(EventArgs e)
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
                AppendLog(string.Format("Wi-Fi 연동 서버 시작됨 — 포트 {0} (자동 검색 UDP {1})", ServerPort, DiscoveryPort));
            }
            catch (Exception ex)
            {
                AppendLog("서버 시작 오류: " + ex.Message);
            }

            _uiTimer.Start();

            // Auto-start BLE HID server so iPhone/iPad can immediately pair in Settings > Bluetooth!
            await StartBleHidAutoAsync();
        }

        private async System.Threading.Tasks.Task StartBleHidAutoAsync()
        {
            try
            {
                string err = await _bleServer.StartAsync();
                if (err == null)
                {
                    _btnBleToggle.Text = "BLE 송출 끄기";
                    _btnBleToggle.BackColor = Color.FromArgb(185, 28, 28);
                }
                else
                {
                    _lblBleStatus.Text = "BLE 안내: " + err + " (Wi-Fi 앱 내 입력 전달은 그대로 작동합니다)";
                    AppendLog("[BLE 안내] " + err);
                }
            }
            catch (Exception ex)
            {
                AppendLog("[BLE 초기화 예외] " + ex.Message);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SetIosControlMode(false);
            UninstallInputHooks();
            NativeMethods.UnregisterHotKey(Handle, HotkeyIdToggleIos);
            NativeMethods.RemoveClipboardFormatListener(Handle);

            _uiTimer.Stop();
            if (_overlayForm != null && !_overlayForm.IsDisposed) _overlayForm.Dispose();
            _streamer.Dispose();
            _wsServer.Dispose();
            _bleServer.Dispose();

            base.OnFormClosing(e);
        }

        private void BuildUi()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(14);
            Controls.Add(root);

            int y = 8;

            // 1. Top Connection Card
            GroupBox grpNet = CreateCard("1. 기기 연결 정보 (같은 Wi-Fi 또는 USB 핫스팟)", 10, y, 690, 96);
            _lblIpInfo = new Label();
            _lblIpInfo.Location = new Point(14, 24);
            _lblIpInfo.Size = new Size(540, 42);
            _lblIpInfo.Font = new Font("Malgun Gothic", 10.0f, FontStyle.Bold);
            _lblIpInfo.ForeColor = Color.FromArgb(96, 165, 250);
            grpNet.Controls.Add(_lblIpInfo);

            _lblClientStatus = new Label();
            _lblClientStatus.Location = new Point(14, 68);
            _lblClientStatus.Size = new Size(540, 22);
            _lblClientStatus.ForeColor = Color.FromArgb(167, 243, 208);
            _lblClientStatus.Text = "Wi-Fi 연결된 iOS 기기: 0대  |  블루투스 연결 기기: 0대";
            grpNet.Controls.Add(_lblClientStatus);

            Button btnRefreshIp = CreateButton("IP 새로고침", 560, 26, 116, 28, false);
            btnRefreshIp.Click += delegate { UpdateNetworkInfo(); };
            grpNet.Controls.Add(btnRefreshIp);
            root.Controls.Add(grpNet);
            y += 104;

            // 2. PRIMARY FEATURE: Laptop Keyboard & Mouse -> iPhone / iPad Card
            GroupBox grpKvm = CreateCard("2. 노트북 키보드·마우스 → 아이폰 / 아이패드 입력 전달 (핵심 기능)", 10, y, 690, 232);

            _lblBleStatus = new Label();
            _lblBleStatus.Location = new Point(14, 24);
            _lblBleStatus.Size = new Size(660, 22);
            _lblBleStatus.ForeColor = Color.FromArgb(253, 224, 71);
            _lblBleStatus.Text = "BLE 상태: 자동 시작 중...";
            grpKvm.Controls.Add(_lblBleStatus);

            _btnToggleIosControl = CreateButton("지금 폰/패드로 입력 전환 (Ctrl+Alt+S)", 14, 52, 260, 34, true);
            _btnToggleIosControl.Click += delegate { SetIosControlMode(!_iosControlActive); };
            grpKvm.Controls.Add(_btnToggleIosControl);

            _btnBleToggle = CreateButton("BLE 송출 켜기", 282, 52, 130, 34, false);
            _btnBleToggle.Click += OnBtnBleToggleClick;
            grpKvm.Controls.Add(_btnBleToggle);

            Label lblEdge = CreateLabel("화면 끝 이동 전환:", 422, 59, 118);
            grpKvm.Controls.Add(lblEdge);

            _cmbEdgeSwitch = new ComboBox();
            _cmbEdgeSwitch.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbEdgeSwitch.Location = new Point(542, 55);
            _cmbEdgeSwitch.Size = new Size(134, 26);
            _cmbEdgeSwitch.BackColor = Color.FromArgb(31, 36, 48);
            _cmbEdgeSwitch.ForeColor = Color.White;
            _cmbEdgeSwitch.Items.AddRange(new object[]
            {
                "단축키만 사용",
                "오른쪽 화면 끝",
                "왼쪽 화면 끝",
                "아래쪽 화면 끝",
                "위쪽 화면 끝"
            });
            _cmbEdgeSwitch.SelectedIndex = 1; // Default: Right screen edge
            _cmbEdgeSwitch.SelectedIndexChanged += delegate { _edgeMode = _cmbEdgeSwitch.SelectedIndex; };
            grpKvm.Controls.Add(_cmbEdgeSwitch);

            _chkCtrlToCmd = new CheckBox();
            _chkCtrlToCmd.Text = "노트북 Ctrl+C/V/X/Z/A 단축키를 iOS용 Cmd(⌘)로 자동 변환";
            _chkCtrlToCmd.Checked = true;
            _chkCtrlToCmd.AutoSize = true;
            _chkCtrlToCmd.Location = new Point(16, 95);
            _chkCtrlToCmd.CheckedChanged += delegate
            {
                if (_bleServer != null) _bleServer.MapCtrlShortcutsToIosCmd = _chkCtrlToCmd.Checked;
            };
            grpKvm.Controls.Add(_chkCtrlToCmd);

            Label lblHangul = CreateLabel("한/영 키 방식:", 435, 95, 92);
            grpKvm.Controls.Add(lblHangul);

            _cmbHangulKey = new ComboBox();
            _cmbHangulKey.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbHangulKey.Location = new Point(530, 92);
            _cmbHangulKey.Size = new Size(146, 26);
            _cmbHangulKey.BackColor = Color.FromArgb(31, 36, 48);
            _cmbHangulKey.ForeColor = Color.White;
            _cmbHangulKey.Items.AddRange(new object[] { "Ctrl+Space (iOS 기본)", "CapsLock" });
            _cmbHangulKey.SelectedIndex = 0;
            _cmbHangulKey.SelectedIndexChanged += delegate
            {
                if (_bleServer != null) _bleServer.UseCtrlSpaceForHangulKey = (_cmbHangulKey.SelectedIndex == 0);
            };
            grpKvm.Controls.Add(_cmbHangulKey);

            // Direct Korean/English text push box over Wi-Fi to Phone/Pad
            Label lblDirect = CreateLabel("즉시 문장 전달:", 14, 130, 100);
            grpKvm.Controls.Add(lblDirect);

            _txtDirectSend = new TextBox();
            _txtDirectSend.Location = new Point(116, 127);
            _txtDirectSend.Size = new Size(440, 26);
            _txtDirectSend.BackColor = Color.FromArgb(31, 36, 48);
            _txtDirectSend.ForeColor = Color.White;
            _txtDirectSend.BorderStyle = BorderStyle.FixedSingle;
            _txtDirectSend.KeyDown += delegate(object s, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter)
                {
                    ke.SuppressKeyPress = true;
                    SendDirectTextToIos();
                }
            };
            grpKvm.Controls.Add(_txtDirectSend);

            Button btnDirectSend = CreateButton("폰/패드로 입력", 564, 125, 112, 28, false);
            btnDirectSend.Click += delegate { SendDirectTextToIos(); };
            grpKvm.Controls.Add(btnDirectSend);

            _lblControlModeBanner = new Label();
            _lblControlModeBanner.Location = new Point(14, 164);
            _lblControlModeBanner.Size = new Size(662, 56);
            _lblControlModeBanner.TextAlign = ContentAlignment.MiddleCenter;
            _lblControlModeBanner.BackColor = Color.FromArgb(31, 36, 48);
            _lblControlModeBanner.ForeColor = Color.FromArgb(196, 203, 215);
            _lblControlModeBanner.Text =
                "현재 입력 대상: Windows 노트북  |  마우스를 화면 끝으로 밀거나 [Ctrl + Alt + S] 를 누르면 폰/패드로 전환!\r\n" +
                "(아이패드는 블루투스 연결 즉시 커서 동작 / 아이폰에서 마우스 커서를 쓰려면 [설정 > 손쉬운 사용 > 터치 > AssistiveTouch] 켜기)";
            grpKvm.Controls.Add(_lblControlModeBanner);

            root.Controls.Add(grpKvm);
            y += 240;

            // 3. Dual Monitor Card
            GroupBox grpMon = CreateCard("3. 듀얼 모니터 스트리밍 설정", 10, y, 690, 114);
            Label lblMon = CreateLabel("전송할 모니터:", 14, 28, 95);
            grpMon.Controls.Add(lblMon);

            _cmbMonitors = new ComboBox();
            _cmbMonitors.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbMonitors.Location = new Point(112, 25);
            _cmbMonitors.Size = new Size(345, 26);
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

            Button btnRefreshMon = CreateButton("새로고침", 465, 24, 95, 28, false);
            btnRefreshMon.Click += delegate { RefreshMonitors(); BroadcastHostInfo(); };
            grpMon.Controls.Add(btnRefreshMon);

            Button btnExtendGuide = CreateButton("화면 확장 안내", 568, 24, 108, 28, false);
            btnExtendGuide.Click += delegate { ShowVirtualMonitorGuide(); };
            grpMon.Controls.Add(btnExtendGuide);

            Label lblFps = CreateLabel("프레임(FPS):", 14, 68, 95);
            grpMon.Controls.Add(lblFps);

            _cmbFps = new ComboBox();
            _cmbFps.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbFps.Location = new Point(112, 65);
            _cmbFps.Size = new Size(125, 26);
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

            Label lblQual = CreateLabel("화질 / 해상도:", 255, 68, 95);
            grpMon.Controls.Add(lblQual);

            _cmbQuality = new ComboBox();
            _cmbQuality.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbQuality.Location = new Point(352, 65);
            _cmbQuality.Size = new Size(324, 26);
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
            y += 122;

            // 4. Clipboard Card
            GroupBox grpClip = CreateCard("4. 양방향 클립보드 공유 (텍스트 + 스크린샷/이미지)", 10, y, 690, 66);
            _chkAutoClipboard = new CheckBox();
            _chkAutoClipboard.Text = "Windows에서 복사(Ctrl+C) 시 연결된 iPhone/iPad로 즉시 자동 전송";
            _chkAutoClipboard.Checked = true;
            _chkAutoClipboard.AutoSize = true;
            _chkAutoClipboard.Location = new Point(16, 28);
            grpClip.Controls.Add(_chkAutoClipboard);

            Button btnPushClip = CreateButton("지금 클립보드 전송", 536, 22, 140, 30, false);
            btnPushClip.Click += delegate { PushCurrentWindowsClipboard(true); };
            grpClip.Controls.Add(btnPushClip);
            root.Controls.Add(grpClip);
            y += 74;

            // 5. Log Box
            _txtLog = new TextBox();
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.Location = new Point(10, y);
            _txtLog.Size = new Size(690, 128);
            _txtLog.BackColor = Color.FromArgb(12, 14, 20);
            _txtLog.ForeColor = Color.FromArgb(156, 163, 175);
            _txtLog.BorderStyle = BorderStyle.FixedSingle;
            _txtLog.Font = new Font("Consolas", 9.0f);
            root.Controls.Add(_txtLog);
        }

        private void SendDirectTextToIos()
        {
            string text = _txtDirectSend.Text;
            if (string.IsNullOrEmpty(text)) return;

            if (_wsServer.ClientCount > 0)
            {
                Dictionary<string, object> msg = new Dictionary<string, object>();
                msg["type"] = "pc_text_input";
                msg["text"] = text;
                _wsServer.BroadcastText(JsonHelper.Serialize(msg));
                AppendLog(string.Format("[노트북 → 폰/패드] 텍스트 입력 전달 ({0}자)", text.Length));
            }
            else
            {
                AppendLog("[알림] Wi-Fi로 연결된 폰/패드 앱이 없습니다. (블루투스 연결 시에는 Ctrl+Alt+S 전환 후 바로 타이핑하세요)");
            }
            _txtDirectSend.Clear();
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
                    _cmbMonitors.SelectedIndex = _cmbMonitors.Items.Count > 1 ? 1 : 0;
            }
        }

        private void UpdateNetworkInfo()
        {
            List<string> ips = GetLocalIPv4Addresses();
            string ipList = ips.Count > 0 ? string.Join("  /  ", ips.ToArray()) : "네트워크 연결 확인 필요";
            _lblIpInfo.Text = string.Format("블루투스 & PC 이름: {0}   |   포트: {1}\r\niOS 앱 연결 주소: {2}", Environment.MachineName, ServerPort, ipList);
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
            int wsClients = _wsServer.ClientCount;
            int bleClients = _bleServer.SubscribedCount;
            int fps = _streamer.MeasuredFps;
            _lblClientStatus.Text = string.Format(
                "Wi-Fi 연결 기기: {0}대 ({1} FPS)   |   블루투스(BLE HID) 연결 기기: {2}대",
                wsClients, fps, bleClients);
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
                        _btnBleToggle.Text = "BLE 송출 끄기";
                        _btnBleToggle.BackColor = Color.FromArgb(185, 28, 28);
                    }
                }
                else
                {
                    if (_iosControlActive && _wsServer.ClientCount == 0)
                        SetIosControlMode(false);
                    _bleServer.Stop();
                    _btnBleToggle.Text = "BLE 송출 켜기";
                    _btnBleToggle.BackColor = Color.FromArgb(38, 43, 56);
                }
            }
            finally
            {
                _btnBleToggle.Enabled = true;
            }
        }

        private bool HasAnyTargetDevice()
        {
            return (_bleServer.IsAdvertising && _bleServer.SubscribedCount > 0) || (_wsServer.ClientCount > 0);
        }

        private void SetIosControlMode(bool active)
        {
            if (active && !_bleServer.IsAdvertising && _wsServer.ClientCount == 0)
            {
                AppendLog("[알림] 연결된 폰/패드가 없습니다. 블루투스에서 이 PC를 페어링하거나 WinPadLink iOS 앱을 연결해 주세요.");
                return;
            }

            if (_iosControlActive == active) return;
            _iosControlActive = active;

            Rectangle primary = Screen.PrimaryScreen.Bounds;
            int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

            if (active)
            {
                _anchorX = primary.Left + primary.Width / 2;
                _anchorY = primary.Top + primary.Height / 2;

                // Place virtual iOS cursor near entry edge so moving back immediately returns to Windows
                _virtualIosX = (_edgeMode == 1) ? 40 : (_edgeMode == 2 ? 960 : 500);
                _virtualIosY = (_edgeMode == 3) ? 40 : (_edgeMode == 4 ? 760 : 400);

                _recenteringCursor = true;
                NativeMethods.SetCursorPos(_anchorX, _anchorY);
                _recenteringCursor = false;
            }
            else
            {
                _bleServer.ReleaseAllInputs();
                _recenteringCursor = true;
                if (_edgeMode == 1) NativeMethods.SetCursorPos(vx + vw - 24, _anchorY);
                else if (_edgeMode == 2) NativeMethods.SetCursorPos(vx + 24, _anchorY);
                else if (_edgeMode == 3) NativeMethods.SetCursorPos(_anchorX, vy + vh - 24);
                else if (_edgeMode == 4) NativeMethods.SetCursorPos(_anchorX, vy + 24);
                _recenteringCursor = false;
            }

            // Notify connected Wi-Fi iOS app of control state change
            if (_wsServer.ClientCount > 0)
            {
                Dictionary<string, object> stateMsg = new Dictionary<string, object>();
                stateMsg["type"] = "pc_control_state";
                stateMsg["active"] = active;
                _wsServer.BroadcastText(JsonHelper.Serialize(stateMsg));
            }

            SafeInvoke(delegate
            {
                if (_iosControlActive)
                {
                    _btnToggleIosControl.Text = "Windows로 입력 복귀 (Ctrl+Alt+S)";
                    _btnToggleIosControl.BackColor = Color.FromArgb(21, 128, 61);
                    _lblControlModeBanner.BackColor = Color.FromArgb(22, 101, 52);
                    _lblControlModeBanner.ForeColor = Color.White;
                    _lblControlModeBanner.Text =
                        "★ 현재 입력 대상: iPhone / iPad (노트북 마우스·키보드 전달 중!)\r\n" +
                        "복귀 방법: 반대쪽 화면 끝으로 마우스를 이동하거나 단축키 [Ctrl + Alt + S] 입력";
                    _overlayForm.ShowBanner(null);
                    AppendLog("입력 대상 전환 -> iPhone / iPad (노트북 키보드·마우스 전달 시작)");
                }
                else
                {
                    _btnToggleIosControl.Text = "지금 폰/패드로 입력 전환 (Ctrl+Alt+S)";
                    _btnToggleIosControl.BackColor = Color.FromArgb(37, 99, 235);
                    _lblControlModeBanner.BackColor = Color.FromArgb(31, 36, 48);
                    _lblControlModeBanner.ForeColor = Color.FromArgb(196, 203, 215);
                    _lblControlModeBanner.Text =
                        "현재 입력 대상: Windows 노트북  |  마우스를 화면 끝으로 밀거나 [Ctrl + Alt + S] 를 누르면 폰/패드로 전환!\r\n" +
                        "(아이패드는 블루투스 연결 즉시 커서 동작 / 아이폰에서 마우스 커서를 쓰려면 [설정 > 손쉬운 사용 > 터치 > AssistiveTouch] 켜기)";
                    _overlayForm.Hide();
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
                    if (msg == NativeMethods.WM_MOUSEMOVE && _edgeMode != 0 && HasAnyTargetDevice())
                    {
                        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                        int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
                        int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                        int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

                        bool hitEdge =
                            (_edgeMode == 1 && info.pt.x >= vx + vw - 2) ||
                            (_edgeMode == 2 && info.pt.x <= vx + 1) ||
                            (_edgeMode == 3 && info.pt.y >= vy + vh - 2) ||
                            (_edgeMode == 4 && info.pt.y <= vy + 1);

                        if (hitEdge)
                        {
                            BeginInvoke((MethodInvoker)delegate { SetIosControlMode(true); });
                        }
                    }
                    return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                // Active Laptop -> Phone/Pad forwarding mode!
                if (msg == NativeMethods.WM_MOUSEMOVE)
                {
                    if (_recenteringCursor)
                        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                    int dx = info.pt.x - _anchorX;
                    int dy = info.pt.y - _anchorY;
                    if (dx != 0 || dy != 0)
                    {
                        // 1) Forward over BLE HID (system-wide iOS/iPadOS cursor)
                        _bleServer.HandleWindowsMouseMove(dx, dy);

                        // 2) Update virtual position & check opposite-edge return back to Windows
                        _virtualIosX += dx;
                        _virtualIosY += dy;

                        bool returnToWindows =
                            (_edgeMode == 1 && _virtualIosX < 0) ||
                            (_edgeMode == 2 && _virtualIosX > 1000) ||
                            (_edgeMode == 3 && _virtualIosY < 0) ||
                            (_edgeMode == 4 && _virtualIosY > 800);

                        if (returnToWindows)
                        {
                            BeginInvoke((MethodInvoker)delegate { SetIosControlMode(false); });
                            return (IntPtr)1;
                        }

                        _virtualIosX = Math.Max(0, Math.Min(1000, _virtualIosX));
                        _virtualIosY = Math.Max(0, Math.Min(800, _virtualIosY));

                        // 3) Forward over Wi-Fi WebSocket to WinPadLink iOS app (throttled to ~60Hz to avoid 1000Hz mouse flood)
                        if (_wsServer.ClientCount > 0)
                        {
                            long nowMs = Environment.TickCount;
                            if (nowMs - _lastWsMouseTick >= 15)
                            {
                                _lastWsMouseTick = nowMs;
                                string json = string.Format(
                                    "{{\"type\":\"pc_mouse_move\",\"dx\":{0},\"dy\":{1},\"nx\":{2},\"ny\":{3}}}",
                                    dx, dy,
                                    (_virtualIosX / 1000.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                                    (_virtualIosY / 800.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
                                _wsServer.BroadcastText(json);
                            }
                        }

                        _recenteringCursor = true;
                        NativeMethods.SetCursorPos(_anchorX, _anchorY);
                        _recenteringCursor = false;
                    }
                    return (IntPtr)1;
                }
                else if (msg == NativeMethods.WM_LBUTTONDOWN) { ForwardMouseButton(1, "left", true); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_LBUTTONUP) { ForwardMouseButton(1, "left", false); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_RBUTTONDOWN) { ForwardMouseButton(2, "right", true); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_RBUTTONUP) { ForwardMouseButton(2, "right", false); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_MBUTTONDOWN) { ForwardMouseButton(4, "middle", true); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_MBUTTONUP) { ForwardMouseButton(4, "middle", false); return (IntPtr)1; }
                else if (msg == NativeMethods.WM_MOUSEWHEEL)
                {
                    short wheel = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                    _bleServer.HandleWindowsMouseWheel(wheel);
                    if (_wsServer.ClientCount > 0)
                    {
                        _wsServer.BroadcastText(string.Format("{{\"type\":\"pc_mouse_wheel\",\"dy\":{0}}}", (int)wheel));
                    }
                    return (IntPtr)1;
                }
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void ForwardMouseButton(int bleBit, string name, bool down)
        {
            _bleServer.HandleWindowsMouseButton(bleBit, down);
            if (_wsServer.ClientCount > 0)
            {
                _wsServer.BroadcastText(string.Format(
                    "{{\"type\":\"pc_mouse_btn\",\"button\":\"{0}\",\"down\":{1}}}",
                    name, down ? "true" : "false"));
            }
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
                if (kb.vkCode == 0xA0 || kb.vkCode == 0xA1 || kb.vkCode == 0x10) _shiftHeld = down;
                if (kb.vkCode == 0x5B || kb.vkCode == 0x5C) _winHeld = down;

                if (_iosControlActive)
                {
                    // Ctrl+Alt+S exits iOS Control Mode back to Windows
                    if (down && _ctrlHeld && _altHeld && kb.vkCode == 0x53)
                    {
                        BeginInvoke((MethodInvoker)delegate { SetIosControlMode(false); });
                        return (IntPtr)1;
                    }

                    if (down || up)
                    {
                        // 1) Forward over BLE HID (system-wide iOS/iPadOS keyboard)
                        _bleServer.HandleWindowsKey(kb.vkCode, down);

                        // 2) Forward over Wi-Fi WebSocket to WinPadLink iOS app
                        if (_wsServer.ClientCount > 0)
                        {
                            Dictionary<string, object> kmsg = new Dictionary<string, object>();
                            kmsg["type"] = "pc_key";
                            kmsg["vk"] = (int)kb.vkCode;
                            kmsg["down"] = down;
                            kmsg["ctrl"] = _ctrlHeld;
                            kmsg["alt"] = _altHeld;
                            kmsg["shift"] = _shiftHeld;
                            kmsg["win"] = _winHeld;
                            string ch = BleHidServer.VkToKeyLabel(kb.vkCode, _shiftHeld);
                            if (ch != null) kmsg["char"] = ch;
                            _wsServer.BroadcastText(JsonHelper.Serialize(kmsg));
                        }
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
                                ms.WriteByte(0x02);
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
                AppendLog("iOS 기기 Wi-Fi 연결됨: " + client.RemoteAddress);
                BroadcastHostInfo();
            });
        }

        private void OnWsClientDisconnected(WsClient client)
        {
            SafeInvoke(delegate
            {
                AppendLog("iOS 기기 Wi-Fi 연결 해제됨: " + client.RemoteAddress);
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
            info["version"] = AppVersion.Current;
            info["pcName"] = Environment.MachineName;
            info["activeMonitor"] = _streamer.MonitorIndex;
            info["width"] = cur.Width;
            info["height"] = cur.Height;
            info["iosControlActive"] = _iosControlActive;
            info["bleConnected"] = _bleServer.SubscribedCount;
            info["monitors"] = monList;
            _wsServer.BroadcastText(JsonHelper.Serialize(info));
        }

        private void OnWsTextMessage(WsClient client, string json)
        {
            Dictionary<string, object> msg = JsonHelper.Parse(json);
            if (msg == null) return;

            string type = JsonHelper.GetString(msg, "type", "");
            if (type == "request_ios_control")
            {
                int active = JsonHelper.GetInt(msg, "active", 1);
                SafeInvoke(delegate { SetIosControlMode(active != 0); });
            }
            else if (type == "mouse_abs")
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
            if (data[0] == 0x02)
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
                "3) 이 프로그램의 [새로고침]을 누르고 '모니터 2 (확장/보조 모니터)'를 선택하면 아이패드/아이폰이 독립된 확장 모니터로 동작합니다!\n\n" +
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
