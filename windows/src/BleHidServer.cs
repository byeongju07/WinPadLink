using System;
using System.Collections.Generic;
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
        private static readonly Guid UuidReportReference = new Guid("00002908-0000-1000-8000-00805F9B34FB");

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
            0x81, 0x02,       //   Input (Data, Variable, Absolute)
            0x95, 0x01,       //   Report Count (1)
            0x75, 0x08,       //   Report Size (8)
            0x81, 0x01,       //   Input (Constant)
            0x95, 0x06,       //   Report Count (6)
            0x75, 0x08,       //   Report Size (8)
            0x15, 0x00,       //   Logical Minimum (0)
            0x25, 0x65,       //   Logical Maximum (101)
            0x05, 0x07,       //   Usage Page (Key Codes)
            0x19, 0x00,       //   Usage Minimum (0)
            0x29, 0x65,       //   Usage Maximum (101)
            0x81, 0x00,       //   Input (Data, Array)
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

        private GattServiceProvider _provider;
        private GattLocalCharacteristic _keyboardReportChar;
        private GattLocalCharacteristic _mouseReportChar;
        private byte _protocolMode = 0x01;
        private byte _modifierState = 0x00;
        private byte _mouseButtons = 0x00;
        private readonly List<byte> _pressedKeys = new List<byte>();
        private readonly object _stateLock = new object();
        private bool _isAdvertising = false;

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
            if (_isAdvertising) return "이미 BLE HID 광고가 실행 중입니다.";

            BluetoothAdapter adapter = await BluetoothAdapter.GetDefaultAsync().ToTask();
            if (adapter == null)
                return "블루투스 어댑터를 찾을 수 없습니다. 블루투스가 켜져 있는지 확인하세요.";
            if (!adapter.IsPeripheralRoleSupported)
                return "이 PC의 블루투스 어댑터는 BLE Peripheral(HID 에뮬레이션) 역할을 지원하지 않습니다.";

            GattServiceProviderResult svcResult = await GattServiceProvider.CreateAsync(GattServiceUuids.HumanInterfaceDevice).ToTask();
            if (svcResult.Error != BluetoothError.Success)
                return "BLE HID 서비스 생성 실패: " + svcResult.Error.ToString();

            _provider = svcResult.ServiceProvider;
            GattLocalService service = _provider.Service;

            // 1. Protocol Mode (0x2A4E)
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

            // 2. HID Information (0x2A4A)
            GattLocalCharacteristicParameters infoParams = new GattLocalCharacteristicParameters();
            infoParams.CharacteristicProperties = GattCharacteristicProperties.Read;
            infoParams.ReadProtectionLevel = GattProtectionLevel.Plain;
            infoParams.StaticValue = (new byte[] { 0x11, 0x01, 0x00, 0x03 }).ToWinRtBuffer();
            await service.CreateCharacteristicAsync(UuidHidInformation, infoParams).ToTask();

            // 3. HID Control Point (0x2A4C)
            GattLocalCharacteristicParameters cpParams = new GattLocalCharacteristicParameters();
            cpParams.CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse;
            cpParams.WriteProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult cpRes = await service.CreateCharacteristicAsync(UuidHidControlPoint, cpParams).ToTask();
            if (cpRes.Error == BluetoothError.Success)
            {
                cpRes.Characteristic.WriteRequested += OnControlPointWrite;
            }

            // 4. Report Map (0x2A4B)
            GattLocalCharacteristicParameters mapParams = new GattLocalCharacteristicParameters();
            mapParams.CharacteristicProperties = GattCharacteristicProperties.Read;
            mapParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            mapParams.StaticValue = HidReportDescriptor.ToWinRtBuffer();
            await service.CreateCharacteristicAsync(UuidReportMap, mapParams).ToTask();

            // 5. Keyboard Input Report (0x2A4D, Report ID = 1)
            GattLocalCharacteristicParameters kbParams = new GattLocalCharacteristicParameters();
            kbParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
            kbParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult kbRes = await service.CreateCharacteristicAsync(UuidReport, kbParams).ToTask();
            if (kbRes.Error != BluetoothError.Success)
                return "키보드 리포트 특성 생성 실패: " + kbRes.Error.ToString();
            _keyboardReportChar = kbRes.Characteristic;
            _keyboardReportChar.ReadRequested += OnKeyboardReportRead;
            _keyboardReportChar.SubscribedClientsChanged += OnSubscribersChanged;

            GattLocalDescriptorParameters kbRefParams = new GattLocalDescriptorParameters();
            kbRefParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            kbRefParams.StaticValue = (new byte[] { 0x01, 0x01 }).ToWinRtBuffer();
            await _keyboardReportChar.CreateDescriptorAsync(UuidReportReference, kbRefParams).ToTask();

            // 6. Mouse Input Report (0x2A4D, Report ID = 2)
            GattLocalCharacteristicParameters msParams = new GattLocalCharacteristicParameters();
            msParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
            msParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            GattLocalCharacteristicResult msRes = await service.CreateCharacteristicAsync(UuidReport, msParams).ToTask();
            if (msRes.Error != BluetoothError.Success)
                return "마우스 리포트 특성 생성 실패: " + msRes.Error.ToString();
            _mouseReportChar = msRes.Characteristic;
            _mouseReportChar.ReadRequested += OnMouseReportRead;
            _mouseReportChar.SubscribedClientsChanged += OnSubscribersChanged;

            GattLocalDescriptorParameters msRefParams = new GattLocalDescriptorParameters();
            msRefParams.ReadProtectionLevel = GattProtectionLevel.EncryptionRequired;
            msRefParams.StaticValue = (new byte[] { 0x02, 0x01 }).ToWinRtBuffer();
            await _mouseReportChar.CreateDescriptorAsync(UuidReportReference, msRefParams).ToTask();

            // Start Advertising
            GattServiceProviderAdvertisingParameters advParams = new GattServiceProviderAdvertisingParameters();
            advParams.IsConnectable = true;
            advParams.IsDiscoverable = true;
            _provider.StartAdvertising(advParams);
            _isAdvertising = true;

            RaiseStatus("BLE HID 광고 중 — iPad/iPhone [설정 > Bluetooth]에서 이 PC 이름(" + Environment.MachineName + ")을 연결하세요.");
            return null;
        }

        public void Stop()
        {
            try
            {
                if (_provider != null && _isAdvertising)
                {
                    _provider.StopAdvertising();
                }
            }
            catch { }
            _isAdvertising = false;
            _provider = null;
            _keyboardReportChar = null;
            _mouseReportChar = null;
            RaiseStatus("BLE HID 중지됨");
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

            lock (_stateLock)
            {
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
            SendKeyboardReport();
        }

        private void SendKeyboardReport()
        {
            GattLocalCharacteristic ch = _keyboardReportChar;
            if (ch == null || ch.SubscribedClients == null || ch.SubscribedClients.Count == 0) return;

            byte[] report = new byte[8];
            lock (_stateLock)
            {
                report[0] = _modifierState;
                report[1] = 0x00;
                for (int i = 0; i < _pressedKeys.Count && i < 6; i++)
                    report[2 + i] = _pressedKeys[i];
            }

            try
            {
                var ignored = ch.NotifyValueAsync(report.ToWinRtBuffer());
            }
            catch { }
        }

        private void SendMouseReport(sbyte dx, sbyte dy, sbyte wheel)
        {
            GattLocalCharacteristic ch = _mouseReportChar;
            if (ch == null || ch.SubscribedClients == null || ch.SubscribedClients.Count == 0) return;

            byte buttons;
            lock (_stateLock) { buttons = _mouseButtons; }

            byte[] report = new byte[4];
            report[0] = buttons;
            report[1] = unchecked((byte)dx);
            report[2] = unchecked((byte)dy);
            report[3] = unchecked((byte)wheel);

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
                RaiseStatus(string.Format("BLE HID 연결됨 ({0}대 기기 구독 중) — Ctrl+Alt+S 로 iOS 제어 전환 가능", count));
            else
                RaiseStatus("BLE HID 광고 중 (연결 대기)");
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
                case 0x14: return 0x39; // CapsLock (한/영 전환 in iOS)
                case 0x15: return 0x39; // Hangul key -> CapsLock for iOS language switch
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
