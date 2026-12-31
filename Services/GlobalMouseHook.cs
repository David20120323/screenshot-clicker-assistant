using System.Runtime.InteropServices;

namespace ScreenshotClicker.Services;

/// <summary>
/// 全局低级鼠标钩子：只上报“真实物理点击”，忽略程序用 SendInput 注入的点击。
/// 必须在有消息循环的 UI 线程上安装。
/// </summary>
public sealed class GlobalMouseHook : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const uint LlmhfInjected = 0x00000001;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    private readonly LowLevelMouseProc _proc;
    private IntPtr _hookHandle;
    private bool _disposed;

    /// <summary>参数为点击的屏幕坐标（物理像素）。</summary>
    public event Action<System.Drawing.Point>? PhysicalClick;

    public GlobalMouseHook()
    {
        _proc = HookCallback;
        var module = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WhMouseLl, _proc, module, 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 &&
            (wParam == (IntPtr)WmLButtonDown || wParam == (IntPtr)WmRButtonDown))
        {
            var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            var injected = (data.Flags & LlmhfInjected) != 0;
            if (!injected)
            {
                PhysicalClick?.Invoke(new System.Drawing.Point(data.Pt.X, data.Pt.Y));
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
