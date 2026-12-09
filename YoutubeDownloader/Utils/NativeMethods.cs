using System.Runtime.InteropServices;

namespace YoutubeDownloader.Utils;

internal static class NativeMethods
{
    public static class Windows
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern int MessageBox(nint hWnd, string text, string caption, uint type);

        [StructLayout(LayoutKind.Sequential)]
        public struct FlashWInfo
        {
            public uint cbSize;
            public nint hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FlashWindowEx(ref FlashWInfo pwfi);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MessageBeep(uint uType);

        // MB_ICONASTERISK
        public static void PlayNotificationSound() => MessageBeep(0x00000040);

        // FLASHW_ALL (3) | FLASHW_TIMERNOFG (12)
        public const uint FlashwAll = 3;
        public const uint FlashwTimerNoFg = 12;

        public static void FlashTaskbar(nint hwnd)
        {
            if (hwnd == 0)
                return;

            var info = new FlashWInfo
            {
                cbSize = (uint)Marshal.SizeOf<FlashWInfo>(),
                hwnd = hwnd,
                dwFlags = FlashwAll | FlashwTimerNoFg,
                uCount = 3,
                dwTimeout = 0,
            };

            FlashWindowEx(ref info);
        }
    }
}
