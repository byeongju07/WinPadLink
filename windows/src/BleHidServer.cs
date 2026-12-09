using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace WinPadLinkHost
{
    internal static class WinRtExt
    {
        public static IBuffer ToWinRtBuffer(this byte[] data)
        {
            DataWriter dw = new DataWriter();
            if (data != null && data.Length > 0)
                dw.WriteBytes(data);
            return dw.DetachBuffer();
        }

        public static Task<T> ToTask<T>(this IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            op.Completed = delegate(IAsyncOperation<T> info, AsyncStatus status)
            {
                try
                {
                    if (status == AsyncStatus.Completed)
                        tcs.TrySetResult(info.GetResults());
                    else if (status == AsyncStatus.Canceled)
                        tcs.TrySetCanceled();
                    else
                        tcs.TrySetException(info.ErrorCode != null ? info.ErrorCode : new Exception("WinRT async failed"));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };
            return tcs.Task;
        }
    }

    internal sealed class BleHidServer : IDisposable
    {
        private static readonly Guid UuidProtocolMode = new Guid("00002A4E-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidReportMap = new Guid("00002A4B-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidHidInformation = new Guid("00002A4A-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidHidControlPoint = new Guid("00002A4C-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidReport = new Guid("00002A4D-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidBootKeyboardInput = new Guid("00002A22-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidBootKeyboardOutput = new Guid("00002A32-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidBootMouseInput = new Guid("00002A33-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidReportReference = new Guid("00002908-0000-1000-8000-00805F9B34FB");
        private static readonly Guid UuidBatteryLevel = new Guid("00002A19-0000-1000-8000-00805F9B34FB");

        // Composite HID Report Map: Keyboard (Input + LED Output, Report ID 1) + Mouse (Buttons + X/Y/Wheel, Report ID 2)
        private static readonly byte[] HidReportDescriptor = new byte[]
        {
            // Keyboard (Report ID 1)
            0x05, 0x01,       // Usage Page (Generic Desktop)
            0x09, 0x06,       // Usage (Keyboard)
            0xA1, 0x01,       // Collection (Application)
            0x85, 0x01,       //   Report ID (1)
            0x05, 0x07,       //   Usage Page (Key Codes)
            0x19, 0xE0,       //   Usage Minimum (224)
            0x29, 0xE7,       //   Usage Maximum (231)
            0x15, 0x00,       //   Logical Minimum (0)
            0x25, 0x01,       //   Logical Maximum (1)
            0x75, 0x01,       //   Report Size (1)
            0x95, 0x08,       //   Report Count (8)
            0x81, 0x02,       //   Input (Data, Variable, Absolute) - Modifier byte
            0x95, 0x01,       //   Report Count (1)
            0x75, 0x08,       //   Report Size (8)
            0x81, 0x01,       //   Input (Constant) - Reserved byte
            0x95, 0x05,       //   Report Count (5)
            0x75, 0x01,       //   Report Size (1)
            0x05, 0x08,       //   Usage Page (LEDs)
            0x19, 0x01,       //   Usage Minimum (Num Lock)
            0x29, 0x05,       //   Usage Maximum (Kana)
            0x91, 0x02,       //   Output (Data, Variable, Absolute) - LED report
            0x95, 0x01,       //   Report Count (1)
            0x75, 0x03,       //   Report Size (3)
            0x91, 0x01,       //   Output (Constant) - LED padding
            0x95, 0x06,       //   Report Count (6)
            0x75, 0x08,       //   Report Size (8)
            0x15, 0x00,       //   Logical Minimum (0)
            0x25, 0x65,       //   Logical Maximum (101)
            0x05, 0x07,       //   Usage Page (Key Codes)
            0x19, 0x00,       //   Usage Minimum (0)
            0x29, 0x65,       //   Usage Maximum (101)
            0x81, 0x00,       //   Input (Data, Array) - 6 Key array
            0xC0,             // End Collection

            // Mouse (Report ID 2)
            0x05, 0x01,       // Usage Page (Generic Desktop)
            0x09, 0x02,       // Usage (Mouse)
            0xA1, 0x01,       // Collection (Application)
            0x85, 0x02,       //   Report ID (2)
            0x09, 0x01,       //   Usage (Pointer)
            0xA1, 0x00,       //   Collection (Physical)
            0x05, 0x09,       //     Usage Page (Buttons)
            0x19, 0x01,       //     Usage Minimum (1)
            0x29, 0x03,       //     Usage Maximum (3)
            0x15, 0x00,       //     Logical Minimum (0)
            0x25, 0x01,       //     Logical Maximum (1)
            0x95, 0x03,       //     Report Count (3)
            0x75, 0x01,       //     Report Size (1)
            0x81, 0x02,       //     Input (Data, Variable, Absolute)
            0x95, 0x01,       //     Report Count (1)
            0x75, 0x05,       //     Report Size (5)
            0x81, 0x01,       //     Input (Constant)
            0x05, 0x01,       //     Usage Page (Generic Desktop)
            0x09, 0x30,       //     Usage (X)
            0x09, 0x31,       //     Usage (Y)
            0x09, 0x38,       //     Usage (Wheel)
            0x15, 0x81,       //     Logical Minimum (-127)
            0x25, 0x7F,       //     Logical Maximum (127)
            0x75, 0x08,       //     Report Size (8)
            0x95, 0x03,       //     Report Count (3)
            0x81, 0x06,       //     Input (Data, Variable, Relative)
            0xC0,             //   End Collection
            0xC0              // End Collection
        };

        private GattServiceProvider _hidProvider;
        private GattServiceProvider _batteryProvider;
        private GattLocalCharacteristic _keyboardReportChar;
        private GattLocalCharacteristic _mouseReportChar;
        private GattLocalCharacteristic _bootKeyboardInputChar;
        private GattLocalCharacteristic _bootMouseInputChar;

        private byte _protocolMode = 0x01;
        private byte _ledState = 0x00;
        private byte _modifierState = 0x00;
        private byte _mouseButtons = 0x00;
        private readonly List<byte> _pressedKeys = new List<byte>();
        private readonly object _stateLock = new object();
        private bool _isAdvertising = false;

        // User-friendly mapping options for Windows -> iPhone/iPad
        public volatile bool MapCtrlShortcutsToIosCmd = true;
        public volatile bool UseCtrlSpaceForHangulKey = true;

        public Action<string> OnStatusChanged;

        public bool IsAdvertising { get { return _isAdvertising; } }

        public int SubscribedCount
        {
            get
            {
                int k = (_keyboardReportChar != null && _keyboardReportChar.SubscribedClients != null) ? _keyboardReportChar.SubscribedClients.Count : 0;
                int m = (_mouseReportChar != null && _mouseReportChar.SubscribedClients != null) ? _mouseReportChar.SubscribedClients.Count : 0;
                return Math.Max(k, m);
            }
        }

        public async Task<string> StartAsync()
        {
            if (_isAdvertising) return null;

            BluetoothAdapter adapter = await BluetoothAdapter.GetDefaultAsync().ToTask();
            if (adapter == null)
                return "블루투스 어댑터를 찾을 수 없습니다. 노트북 블루투스를 켜주세요.";
            if (!adapter.IsPeripheralRoleSupported)
                return "이 노트북의 블루투스 어댑터는 BLE Peripheral(HID 전송) 기능을 지원하지 않습니다.";

            // 1. Start Battery Service (0x180F) — required/expected by iOS/iPadOS for BLE HID devices
            try
            {
                GattServiceProviderResult batSvc = await GattServiceProvider.CreateAsync(GattServiceUuids.Battery).ToTask();
                if (batSvc.Error == BluetoothError.Success)
                {
                    _batteryProvider = batSvc.ServiceProvider;
                    GattLocalCharacteristicParameters batParams = new GattLocalCharacteristicParameters();
                    batParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
                    batParams.ReadProtectionLevel = GattProtectionLevel.Plain;
                    batParams.StaticValue = (new byte[] { 100 }).ToWinRtBuffer();
                    await _batteryProvider.Service.CreateCharacteristicAsync(UuidBatteryLevel, batParams).ToTask();

                    GattServiceProviderAdvertisingParameters batAdv = new GattServiceProviderAdvertisingParameters();
                    batAdv.IsConnectable = true;
                    batAdv.IsDiscoverable = false;
                    _batteryProvider.StartAdvertising(batAdv);
                }
            }
            catch { }

            // 2. Start HID Service (0x1812)
            GattServiceProviderResult svcResult = await GattServiceProvider.CreateAsync(GattServiceUuids.HumanInterfaceDevice).ToTask();
            if (svcResult.Error != BluetoothError.Success)
                return "BLE HID 서비스 생성 실패: " + svcResult.Error.ToString();

            _hidProvider = svcResult.ServiceProvider;
            GattLocalService service = _hidProvider.Service;

            // Protocol Mode (0x2A4E)
            GattLocalCharacteristicParameters protoParams = new GattLocalCharacteristicParameters();
            protoParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.WriteWithoutResponse;
            protoParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            protoParams.WriteProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult protoRes = await service.CreateCharacteristicAsync(UuidProtocolMode, protoParams).ToTask();
            if (protoRes.Error == BluetoothError.Success)
            {
                protoRes.Characteristic.ReadRequested += OnProtocolModeRead;
                protoRes.Characteristic.WriteRequested += OnProtocolModeWrite;
            }

            // HID Information (0x2A4A)
            GattLocalCharacteristicParameters infoParams = new GattLocalCharacteristicParameters();
            infoParams.CharacteristicProperties = GattCharacteristicProperties.Read;
            infoParams.ReadProtectionLevel = GattProtectionLevel.Plain;
            infoParams.StaticValue = (new byte[] { 0x11, 0x01, 0x00, 0x03 }).ToWinRtBuffer();
            await service.CreateCharacteristicAsync(UuidHidInformation, infoParams).ToTask();

            // HID Control Point (0x2A4C)
            GattLocalCharacteristicParameters cpParams = new GattLocalCharacteristicParameters();
            cpParams.CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse;
            cpParams.WriteProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult cpRes = await service.CreateCharacteristicAsync(UuidHidControlPoint, cpParams).ToTask();
            if (cpRes.Error == BluetoothError.Success)
            {
                cpRes.Characteristic.WriteRequested += OnControlPointWrite;
            }

            // Report Map (0x2A4B)
            GattLocalCharacteristicParameters mapParams = new GattLocalCharacteristicParameters();
            mapParams.CharacteristicProperties = GattCharacteristicProperties.Read;
            mapParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            mapParams.StaticValue = HidReportDescriptor.ToWinRtBuffer();
            await service.CreateCharacteristicAsync(UuidReportMap, mapParams).ToTask();

            // Boot Keyboard Input (0x2A22) & Output (0x2A32) & Boot Mouse Input (0x2A33)
            GattLocalCharacteristicParameters bootKbInParams = new GattLocalCharacteristicParameters();
            bootKbInParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
            bootKbInParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult bootKbInRes = await service.CreateCharacteristicAsync(UuidBootKeyboardInput, bootKbInParams).ToTask();
            if (bootKbInRes.Error == BluetoothError.Success)
            {
                _bootKeyboardInputChar = bootKbInRes.Characteristic;
                _bootKeyboardInputChar.ReadRequested += OnKeyboardReportRead;
            }

            GattLocalCharacteristicParameters bootKbOutParams = new GattLocalCharacteristicParameters();
            bootKbOutParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse;
            bootKbOutParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            bootKbOutParams.WriteProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult bootKbOutRes = await service.CreateCharacteristicAsync(UuidBootKeyboardOutput, bootKbOutParams).ToTask();
            if (bootKbOutRes.Error == BluetoothError.Success)
            {
                bootKbOutRes.Characteristic.ReadRequested += OnLedReportRead;
                bootKbOutRes.Characteristic.WriteRequested += OnLedReportWrite;
            }

            GattLocalCharacteristicParameters bootMsInParams = new GattLocalCharacteristicParameters();
            bootMsInParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
            bootMsInParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult bootMsInRes = await service.CreateCharacteristicAsync(UuidBootMouseInput, bootMsInParams).ToTask();
            if (bootMsInRes.Error == BluetoothError.Success)
            {
                _bootMouseInputChar = bootMsInRes.Characteristic;
                _bootMouseInputChar.ReadRequested += OnMouseReportRead;
            }

            // Keyboard Input Report (0x2A4D, Report ID = 1, Type = 1 Input)
            GattLocalCharacteristicParameters kbParams = new GattLocalCharacteristicParameters();
            kbParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
            kbParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult kbRes = await service.CreateCharacteristicAsync(UuidReport, kbParams).ToTask();
            if (kbRes.Error != BluetoothError.Success)
                return "키보드 리포트 생성 실패: " + kbRes.Error.ToString();
            _keyboardReportChar = kbRes.Characteristic;
            _keyboardReportChar.ReadRequested += OnKeyboardReportRead;
            _keyboardReportChar.SubscribedClientsChanged += OnSubscribersChanged;

            GattLocalDescriptorParameters kbRefParams = new GattLocalDescriptorParameters();
            kbRefParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            kbRefParams.StaticValue = (new byte[] { 0x01, 0x01 }).ToWinRtBuffer();
            await _keyboardReportChar.CreateDescriptorAsync(UuidReportReference, kbRefParams).ToTask();

            // Keyboard Output Report for LEDs (0x2A4D, Report ID = 1, Type = 2 Output)
            GattLocalCharacteristicParameters kbOutParams = new GattLocalCharacteristicParameters();
            kbOutParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse;
            kbOutParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            kbOutParams.WriteProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult kbOutRes = await service.CreateCharacteristicAsync(UuidReport, kbOutParams).ToTask();
            if (kbOutRes.Error == BluetoothError.Success)
            {
                kbOutRes.Characteristic.ReadRequested += OnLedReportRead;
                kbOutRes.Characteristic.WriteRequested += OnLedReportWrite;
                GattLocalDescriptorParameters kbOutRef = new GattLocalDescriptorParameters();
                kbOutRef.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
                kbOutRef.StaticValue = (new byte[] { 0x01, 0x02 }).ToWinRtBuffer();
                await kbOutRes.Characteristic.CreateDescriptorAsync(UuidReportReference, kbOutRef).ToTask();
            }

            // Mouse Input Report (0x2A4D, Report ID = 2, Type = 1 Input)
            GattLocalCharacteristicParameters msParams = new GattLocalCharacteristicParameters();
            msParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
            msParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult msRes = await service.CreateCharacteristicAsync(UuidReport, msParams).ToTask();
            if (msRes.Error != BluetoothError.Success)
                return "마우스 리포트 생성 실패: " + msRes.Error.ToString();
            _mouseReportChar = msRes.Characteristic;
            _mouseReportChar.ReadRequested += OnMouseReportRead;
            _mouseReportChar.SubscribedClientsChanged += OnSubscribersChanged;

            GattLocalDescriptorParameters msRefParams = new GattLocalDescriptorParameters();
            msRefParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            msRefParams.StaticValue = (new byte[] { 0x02, 0x01 }).ToWinRtBuffer();
            await _mouseReportChar.CreateDescriptorAsync(UuidReportReference, msRefParams).ToTask();

            // Advertise HID Service prominently
            GattServiceProviderAdvertisingParameters advParams = new GattServiceProviderAdvertisingParameters();
            advParams.IsConnectable = true;
            advParams.IsDiscoverable = true;
            _hidProvider.StartAdvertising(advParams);
            _isAdvertising = true;

            RaiseStatus("블루투스 연결 대기 중 — 폰/패드 [설정 > Bluetooth]에서 '" + Environment.MachineName + "'을(를) 탭해 페어링하세요.");
            return null;
        }

        public void Stop()
        {
            try { if (_hidProvider != null && _isAdvertising) _hidProvider.StopAdvertising(); } catch { }
            try { if (_batteryProvider != null) _batteryProvider.StopAdvertising(); } catch { }
            _isAdvertising = false;
            _hidProvider = null;
            _batteryProvider = null;
            _keyboardReportChar = null;
            _mouseReportChar = null;
            _bootKeyboardInputChar = null;
            _bootMouseInputChar = null;
            RaiseStatus("BLE 키보드·마우스 송출 중지됨");
        }

        public void ReleaseAllInputs()
        {
            lock (_stateLock)
            {
                _modifierState = 0;
                _mouseButtons = 0;
                _pressedKeys.Clear();
            }
            SendKeyboardReport();
            SendMouseReport(0, 0, 0);
        }

        public void HandleWindowsMouseMove(int dx, int dy)
        {
            if (!_isAdvertising || _mouseReportChar == null) return;
            while (dx != 0 || dy != 0)
            {
                int stepX = Math.Max(-127, Math.Min(127, dx));
                int stepY = Math.Max(-127, Math.Min(127, dy));
                SendMouseReport((sbyte)stepX, (sbyte)stepY, 0);
                dx -= stepX;
                dy -= stepY;
            }
        }

        public void HandleWindowsMouseButton(int buttonBit, bool down)
        {
            lock (_stateLock)
            {
                if (down) _mouseButtons = (byte)(_mouseButtons | buttonBit);
                else _mouseButtons = (byte)(_mouseButtons & ~buttonBit);
            }
            SendMouseReport(0, 0, 0);
        }

        public void HandleWindowsMouseWheel(int wheelDelta)
        {
            int ticks = wheelDelta / 120;
            if (ticks == 0) ticks = wheelDelta > 0 ? 1 : -1;
            ticks = Math.Max(-127, Math.Min(127, ticks));
            SendMouseReport(0, 0, (sbyte)ticks);
        }

        public void HandleWindowsKey(uint vkCode, bool down)
        {
            // Korean Hangul toggle key (VK_HANGUL = 0x15): send Ctrl+Space (universal iOS input switch) or CapsLock
            if (vkCode == 0x15 && UseCtrlSpaceForHangulKey)
            {
                if (down)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        SendRawKeyTap(0x01, 0x2C); // LCtrl + Space -> switches language on iPhone & iPad!
                    });
                }
                return;
            }

            byte modBit = VkToHidModifierBit(vkCode);
            if (modBit != 0)
            {
                lock (_stateLock)
                {
                    if (down) _modifierState = (byte)(_modifierState | modBit);
                    else _modifierState = (byte)(_modifierState & ~modBit);
                }
                SendKeyboardReport();
                return;
            }

            byte usage = VkToHidUsage(vkCode);
            if (usage == 0) return;

            // Optional smart Ctrl -> Cmd(GUI) translation for common iOS shortcuts (C, V, X, Z, A, F, S, W, T, N, H)
            bool translateCtrlToCmd = false;
            lock (_stateLock)
            {
                bool ctrlOnly = (_modifierState == 0x01 || _modifierState == 0x10);
                if (MapCtrlShortcutsToIosCmd && ctrlOnly && IsCommonShortcutKey(vkCode))
                {
                    translateCtrlToCmd = true;
                }

                if (down)
                {
                    if (!_pressedKeys.Contains(usage) && _pressedKeys.Count < 6)
                        _pressedKeys.Add(usage);
                }
                else
                {
                    _pressedKeys.Remove(usage);
                }
            }

            if (translateCtrlToCmd)
            {
                SendKeyboardReportWithCustomModifier(down ? (byte)0x08 : _modifierState); // 0x08 = Left GUI (Command ⌘)
            }
            else
            {
                SendKeyboardReport();
            }
        }

        private static bool IsCommonShortcutKey(uint vk)
        {
            return vk == 'C' || vk == 'V' || vk == 'X' || vk == 'Z' ||
                   vk == 'A' || vk == 'F' || vk == 'S' || vk == 'T' || vk == 'W';
        }

        private void SendRawKeyTap(byte mod, byte usage)
        {
            GattLocalCharacteristic ch = _keyboardReportChar;
            if (ch == null || ch.SubscribedClients == null || ch.SubscribedClients.Count == 0) return;

            byte[] downReport = new byte[] { mod, 0, usage, 0, 0, 0, 0, 0 };
            byte[] upReport = new byte[8];
            try
            {
                var r1 = ch.NotifyValueAsync(downReport.ToWinRtBuffer());
                Thread.Sleep(25);
                var r2 = ch.NotifyValueAsync(upReport.ToWinRtBuffer());
            }
            catch { }
        }

        private void SendKeyboardReport()
        {
            byte mod;
            lock (_stateLock) { mod = _modifierState; }
            SendKeyboardReportWithCustomModifier(mod);
        }

        private void SendKeyboardReportWithCustomModifier(byte mod)
        {
            byte[] report = new byte[8];
            lock (_stateLock)
            {
                report[0] = mod;
                report[1] = 0x00;
                for (int i = 0; i < _pressedKeys.Count && i < 6; i++)
                    report[2 + i] = _pressedKeys[i];
            }

            GattLocalCharacteristic ch = (_protocolMode == 0x00 && _bootKeyboardInputChar != null) ? _bootKeyboardInputChar : _keyboardReportChar;
            if (ch == null || ch.SubscribedClients == null || ch.SubscribedClients.Count == 0) return;
            try
            {
                var ignored = ch.NotifyValueAsync(report.ToWinRtBuffer());
            }
            catch { }
        }

        private void SendMouseReport(sbyte dx, sbyte dy, sbyte wheel)
        {
            byte buttons;
            lock (_stateLock) { buttons = _mouseButtons; }

            byte[] report = new byte[4];
            report[0] = buttons;
            report[1] = unchecked((byte)dx);
            report[2] = unchecked((byte)dy);
            report[3] = unchecked((byte)wheel);

            GattLocalCharacteristic ch = (_protocolMode == 0x00 && _bootMouseInputChar != null) ? _bootMouseInputChar : _mouseReportChar;
            if (ch == null || ch.SubscribedClients == null || ch.SubscribedClients.Count == 0) return;
            try
            {
                var ignored = ch.NotifyValueAsync(report.ToWinRtBuffer());
            }
            catch { }
        }

        private void OnSubscribersChanged(GattLocalCharacteristic sender, object args)
        {
            int count = SubscribedCount;
            if (count > 0)
                RaiseStatus(string.Format("폰/패드 블루투스 연결됨 ({0}대) — 화면 끝으로 이동하거나 Ctrl+Alt+S 로 즉시 제어!", count));
            else
                RaiseStatus("블루투스 연결 대기 중 — 폰/패드 [설정 > Bluetooth]에서 '" + Environment.MachineName + "' 선택");
        }

        private async void OnProtocolModeRead(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattReadRequest req = await args.GetRequestAsync().ToTask();
                if (req != null)
                    req.RespondWithValue((new byte[] { _protocolMode }).ToWinRtBuffer());
            }
            finally { deferral.Complete(); }
        }

        private async void OnProtocolModeWrite(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattWriteRequest req = await args.GetRequestAsync().ToTask();
                if (req != null && req.Value != null && req.Value.Length > 0)
                {
                    DataReader r = DataReader.FromBuffer(req.Value);
                    _protocolMode = r.ReadByte();
                    if (req.Option == GattWriteOption.WriteWithResponse)
                        req.Respond();
                }
            }
            finally { deferral.Complete(); }
        }

        private async void OnControlPointWrite(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattWriteRequest req = await args.GetRequestAsync().ToTask();
                if (req != null && req.Option == GattWriteOption.WriteWithResponse)
                    req.Respond();
            }
            finally { deferral.Complete(); }
        }

        private async void OnLedReportRead(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattReadRequest req = await args.GetRequestAsync().ToTask();
                if (req != null)
                    req.RespondWithValue((new byte[] { _ledState }).ToWinRtBuffer());
            }
            finally { deferral.Complete(); }
        }

        private async void OnLedReportWrite(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattWriteRequest req = await args.GetRequestAsync().ToTask();
                if (req != null && req.Value != null && req.Value.Length > 0)
                {
                    DataReader r = DataReader.FromBuffer(req.Value);
                    _ledState = r.ReadByte();
                    if (req.Option == GattWriteOption.WriteWithResponse)
                        req.Respond();
                }
            }
            finally { deferral.Complete(); }
        }

        private async void OnKeyboardReportRead(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattReadRequest req = await args.GetRequestAsync().ToTask();
                if (req != null)
                    req.RespondWithValue((new byte[8]).ToWinRtBuffer());
            }
            finally { deferral.Complete(); }
        }

        private async void OnMouseReportRead(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            Deferral deferral = args.GetDeferral();
            try
            {
                GattReadRequest req = await args.GetRequestAsync().ToTask();
                if (req != null)
                    req.RespondWithValue((new byte[4]).ToWinRtBuffer());
            }
            finally { deferral.Complete(); }
        }

        private void RaiseStatus(string msg)
        {
            if (OnStatusChanged != null)
                OnStatusChanged(msg);
        }

        private static byte VkToHidModifierBit(uint vk)
        {
            switch (vk)
            {
                case 0xA2: case 0x11: return 0x01; // LCtrl
                case 0xA0: case 0x10: return 0x02; // LShift
                case 0xA4: case 0x12: return 0x04; // LAlt (Option on iOS)
                case 0x5B: return 0x08;            // LWin (Cmd on iOS)
                case 0xA3: return 0x10;            // RCtrl
                case 0xA1: return 0x20;            // RShift
                case 0xA5: return 0x40;            // RAlt
                case 0x5C: return 0x80;            // RWin
                default: return 0x00;
            }
        }

        public static string VkToKeyLabel(uint vk, bool shift)
        {
            if (vk >= 'A' && vk <= 'Z')
            {
                char c = (char)vk;
                return shift ? c.ToString() : char.ToLowerInvariant(c).ToString();
            }
            if (vk >= '0' && vk <= '9')
            {
                string shiftedDigits = ")!@#$%^&*(";
                int idx = (int)(vk - '0');
                return shift ? shiftedDigits[idx].ToString() : ((char)vk).ToString();
            }
            switch (vk)
            {
                case 0x20: return " ";
                case 0x0D: return "\n";
                case 0x09: return "\t";
                case 0xBD: return shift ? "_" : "-";
                case 0xBB: return shift ? "+" : "=";
                case 0xDB: return shift ? "{" : "[";
                case 0xDD: return shift ? "}" : "]";
                case 0xDC: return shift ? "|" : "\\";
                case 0xBA: return shift ? ":" : ";";
                case 0xDE: return shift ? "\"" : "'";
                case 0xC0: return shift ? "~" : "`";
                case 0xBC: return shift ? "<" : ",";
                case 0xBE: return shift ? ">" : ".";
                case 0xBF: return shift ? "?" : "/";
                default: return null;
            }
        }

        private static byte VkToHidUsage(uint vk)
        {
            if (vk >= 'A' && vk <= 'Z')
                return (byte)(0x04 + (vk - 'A'));
            if (vk >= '1' && vk <= '9')
                return (byte)(0x1E + (vk - '1'));
            if (vk == '0')
                return 0x27;
            if (vk >= 0x70 && vk <= 0x7B) // F1..F12
                return (byte)(0x3A + (vk - 0x70));

            switch (vk)
            {
                case 0x0D: return 0x28; // Enter
                case 0x1B: return 0x29; // Esc
                case 0x08: return 0x2A; // Backspace
                case 0x09: return 0x2B; // Tab
                case 0x20: return 0x2C; // Space
                case 0xBD: return 0x2D; // -
                case 0xBB: return 0x2E; // =
                case 0xDB: return 0x2F; // [
                case 0xDD: return 0x30; // ]
                case 0xDC: return 0x31; // \
                case 0xBA: return 0x33; // ;
                case 0xDE: return 0x34; // '
                case 0xC0: return 0x35; // `
                case 0xBC: return 0x36; // ,
                case 0xBE: return 0x37; // .
                case 0xBF: return 0x38; // /
                case 0x14: return 0x39; // CapsLock
                case 0x15: return 0x39; // Hangul fallback to CapsLock
                case 0x2D: return 0x49; // Insert
                case 0x24: return 0x4A; // Home
                case 0x21: return 0x4B; // PageUp
                case 0x2E: return 0x4C; // Delete
                case 0x23: return 0x4D; // End
                case 0x22: return 0x4E; // PageDown
                case 0x27: return 0x4F; // Right
                case 0x25: return 0x50; // Left
                case 0x28: return 0x51; // Down
                case 0x26: return 0x52; // Up
                default: return 0x00;
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
