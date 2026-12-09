using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WinPadLinkHost
{
    internal static class InputInjector
    {
        public static void MoveAbsoluteOnMonitor(Rectangle monitorBounds, double normX, double normY)
        {
            if (normX < 0) normX = 0;
            if (normX > 1) normX = 1;
            if (normY < 0) normY = 0;
            if (normY > 1) normY = 1;

            int targetX = monitorBounds.Left + (int)Math.Round(normX * Math.Max(1, monitorBounds.Width - 1));
            int targetY = monitorBounds.Top + (int)Math.Round(normY * Math.Max(1, monitorBounds.Height - 1));

            int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN) - 1);
            int vh = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN) - 1);

            int absX = (int)Math.Round(((targetX - vx) * 65535.0) / vw);
            int absY = (int)Math.Round(((targetY - vy) * 65535.0) / vh);

            SendMouse(absX, absY, 0, NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK);
        }

        public static void MoveRelative(int dx, int dy)
        {
            if (dx == 0 && dy == 0) return;
            SendMouse(dx, dy, 0, NativeMethods.MOUSEEVENTF_MOVE);
        }

        public static void MouseButton(string button, string action)
        {
            uint flag = 0;
            if (button == "right")
            {
                if (action == "down") flag = NativeMethods.MOUSEEVENTF_RIGHTDOWN;
                else if (action == "up") flag = NativeMethods.MOUSEEVENTF_RIGHTUP;
                else if (action == "click")
                {
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_RIGHTDOWN);
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_RIGHTUP);
                    return;
                }
            }
            else if (button == "middle")
            {
                if (action == "down") flag = NativeMethods.MOUSEEVENTF_MIDDLEDOWN;
                else if (action == "up") flag = NativeMethods.MOUSEEVENTF_MIDDLEUP;
                else if (action == "click")
                {
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_MIDDLEDOWN);
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_MIDDLEUP);
                    return;
                }
            }
            else
            {
                if (action == "down") flag = NativeMethods.MOUSEEVENTF_LEFTDOWN;
                else if (action == "up") flag = NativeMethods.MOUSEEVENTF_LEFTUP;
                else if (action == "click")
                {
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_LEFTDOWN);
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_LEFTUP);
                    return;
                }
                else if (action == "double")
                {
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_LEFTDOWN);
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_LEFTUP);
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_LEFTDOWN);
                    SendMouse(0, 0, 0, NativeMethods.MOUSEEVENTF_LEFTUP);
                    return;
                }
            }

            if (flag != 0)
            {
                SendMouse(0, 0, 0, flag);
            }
        }

        public static void MouseScroll(int deltaY, int deltaX)
        {
            if (deltaY != 0)
            {
                SendMouse(0, 0, unchecked((uint)deltaY), NativeMethods.MOUSEEVENTF_WHEEL);
            }
            if (deltaX != 0)
            {
                SendMouse(0, 0, unchecked((uint)deltaX), NativeMethods.MOUSEEVENTF_HWHEEL);
            }
        }

        public static void TypeUnicodeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            foreach (char ch in text)
            {
                if (ch == '\r') continue;
                if (ch == '\n')
                {
                    SendVirtualKey(0x0D, "tap"); // VK_RETURN
                    continue;
                }

                NativeMethods.INPUT[] inputs = new NativeMethods.INPUT[2];
                inputs[0].type = NativeMethods.INPUT_KEYBOARD;
                inputs[0].U.ki.wVk = 0;
                inputs[0].U.ki.wScan = ch;
                inputs[0].U.ki.dwFlags = NativeMethods.KEYEVENTF_UNICODE;

                inputs[1].type = NativeMethods.INPUT_KEYBOARD;
                inputs[1].U.ki.wVk = 0;
                inputs[1].U.ki.wScan = ch;
                inputs[1].U.ki.dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP;

                NativeMethods.SendInput(2, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
            }
        }

        public static void SendVirtualKey(ushort vk, string action)
        {
            bool extended = IsExtendedKey(vk);
            uint extFlag = extended ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0u;

            if (action == "down")
            {
                SendKeySingle(vk, extFlag);
            }
            else if (action == "up")
            {
                SendKeySingle(vk, extFlag | NativeMethods.KEYEVENTF_KEYUP);
            }
            else
            {
                SendKeySingle(vk, extFlag);
                SendKeySingle(vk, extFlag | NativeMethods.KEYEVENTF_KEYUP);
            }
        }

        public static void SendCombo(ushort[] modifiers, ushort mainKey)
        {
            if (modifiers != null)
            {
                for (int i = 0; i < modifiers.Length; i++)
                    SendVirtualKey(modifiers[i], "down");
            }

            if (mainKey != 0)
                SendVirtualKey(mainKey, "tap");

            if (modifiers != null)
            {
                for (int i = modifiers.Length - 1; i >= 0; i--)
                    SendVirtualKey(modifiers[i], "up");
            }
        }

        private static bool IsExtendedKey(ushort vk)
        {
            return vk == 0x21 || vk == 0x22 || vk == 0x23 || vk == 0x24 ||
                   vk == 0x25 || vk == 0x26 || vk == 0x27 || vk == 0x28 ||
                   vk == 0x2D || vk == 0x2E || vk == 0x5B || vk == 0x5C;
        }

        private static void SendKeySingle(ushort vk, uint flags)
        {
            NativeMethods.INPUT[] input = new NativeMethods.INPUT[1];
            input[0].type = NativeMethods.INPUT_KEYBOARD;
            input[0].U.ki.wVk = vk;
            input[0].U.ki.dwFlags = flags;
            NativeMethods.SendInput(1, input, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static void SendMouse(int dx, int dy, uint data, uint flags)
        {
            NativeMethods.INPUT[] input = new NativeMethods.INPUT[1];
            input[0].type = NativeMethods.INPUT_MOUSE;
            input[0].U.mi.dx = dx;
            input[0].U.mi.dy = dy;
            input[0].U.mi.mouseData = data;
            input[0].U.mi.dwFlags = flags;
            NativeMethods.SendInput(1, input, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }
    }
}
