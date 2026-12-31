using System.Diagnostics;
using System.Runtime.InteropServices;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

/// <summary>
/// 长按连点：用低级鼠标钩子接管真实按键。
/// 短按（松开时还没到判定时间）补发一次正常单击，长按超过判定时间后按固定间隔持续点击，松手立即停止。
/// 钩子必须安装在有消息循环的 UI 线程；点击由后台线程发出，回调里不做耗时操作。
/// </summary>
public sealed class LongPressClicker : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const uint LlmhfInjected = 0x00000001;

    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;

    // 自动化自测：带这个 dwExtraInfo 标记的注入事件也当真实按键处理（普通程序不会用这个值）。
    private static readonly IntPtr SelfTestMark = new(0x53434C50);

    private enum PressState
    {
        Idle,
        Holding,
        Repeating
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point32 Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point32 point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private readonly object _sync = new();
    private readonly AutoResetEvent _signal = new(false);
    private LongPressOptions _options;
    private LowLevelMouseProc? _proc;
    private IntPtr _hook;
    private Thread? _worker;
    private volatile bool _running;
    private bool _disposed;

    private PressState _state = PressState.Idle;
    private bool _buttonIsRight;
    private bool _released;
    private long _holdStart;
    private long _clickCount;

    public LongPressClicker(LongPressOptions options)
    {
        _options = options.Clone();
        _options.Normalize();
    }

    public bool IsRunning => _running;

    /// <summary>累计发出的模拟点击次数。</summary>
    public long ClickCount => Interlocked.Read(ref _clickCount);

    public void ResetCount() => Interlocked.Exchange(ref _clickCount, 0);

    public void UpdateOptions(LongPressOptions options)
    {
        var copy = options.Clone();
        copy.Normalize();
        _options = copy;
    }

    public bool Start()
    {
        if (_disposed || _running)
        {
            return _running;
        }

        _proc = HookCallback;
        var module = GetModuleHandle(null);
        _hook = SetWindowsHookEx(WhMouseLl, _proc, module, 0);
        if (_hook == IntPtr.Zero)
        {
            _proc = null;
            return false;
        }

        _running = true;
        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "LongPressClicker"
        };
        _worker.Start();
        return true;
    }

    public void Stop()
    {
        if (!_running && _hook == IntPtr.Zero)
        {
            return;
        }

        _running = false;
        _signal.Set();

        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        lock (_sync)
        {
            _state = PressState.Idle;
            _released = false;
        }

        var worker = _worker;
        _worker = null;
        if (worker is { IsAlive: true })
        {
            worker.Join(400);
        }
    }

    private bool HandlesButton(bool isRight)
    {
        return _options.Button switch
        {
            LongPressButton.Left => !isRight,
            LongPressButton.Right => isRight,
            _ => true
        };
    }

    private static bool IsOverOwnWindow(Point32 point)
    {
        var hwnd = WindowFromPoint(point);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || !_running || _worker is not { IsAlive: true })
        {
            // 没在运行或计时线程已退出时一律放行，避免把鼠标按键吞掉。
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        var message = wParam.ToInt32();

        if (message == WmLButtonDown || message == WmRButtonDown)
        {
            var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            if ((data.Flags & LlmhfInjected) != 0 && data.DwExtraInfo != SelfTestMark)
            {
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            var isRight = message == WmRButtonDown;
            if (!HandlesButton(isRight) || IsOverOwnWindow(data.Pt))
            {
                // 不接管：自己界面的点击照常，方便改参数、拖滑块。
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            lock (_sync)
            {
                if (_state != PressState.Idle)
                {
                    return CallNextHookEx(_hook, nCode, wParam, lParam);
                }

                _state = PressState.Holding;
                _buttonIsRight = isRight;
                _released = false;
                _holdStart = Stopwatch.GetTimestamp();
            }

            _signal.Set();
            // 吞掉物理按下：目标程序一开始不会收到“按住”，短按会在松手时补发一次完整单击。
            return (IntPtr)1;
        }

        if (message == WmLButtonUp || message == WmRButtonUp)
        {
            var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            if ((data.Flags & LlmhfInjected) != 0 && data.DwExtraInfo != SelfTestMark)
            {
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            var isRight = message == WmRButtonUp;
            var swallow = false;
            lock (_sync)
            {
                if (_state != PressState.Idle && _buttonIsRight == isRight)
                {
                    _released = true;
                    swallow = true;
                }
            }

            if (swallow)
            {
                _signal.Set();
                return (IntPtr)1;
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void WorkerLoop()
    {
        try
        {
            WorkerLoopCore();
        }
        catch
        {
            // 线程异常时立即退出拦截，让鼠标恢复正常，不影响用户操作。
            lock (_sync)
            {
                _state = PressState.Idle;
                _released = false;
            }
        }
        finally
        {
            _running = false;
        }
    }

    private void WorkerLoopCore()
    {
        while (_running)
        {
            _signal.WaitOne(100);
            if (!_running)
            {
                return;
            }

            bool isRight;
            bool released;
            long holdStart;
            lock (_sync)
            {
                if (_state != PressState.Holding)
                {
                    continue;
                }

                isRight = _buttonIsRight;
                released = _released;
                holdStart = _holdStart;
            }

            var holdMs = (int)Math.Round(_options.HoldSeconds * 1000);
            while (!released && _running)
            {
                if (Stopwatch.GetElapsedTime(holdStart).TotalMilliseconds >= holdMs)
                {
                    break;
                }

                lock (_sync)
                {
                    released = _released;
                }

                if (!released)
                {
                    Thread.Sleep(8);
                }
            }

            lock (_sync)
            {
                released = _released;
            }

            if (released)
            {
                // 短按：松手时补一次正常单击，保持原来的点击习惯。
                lock (_sync)
                {
                    _state = PressState.Idle;
                    _released = false;
                }

                SendClick(isRight, _options.PressMs);
                continue;
            }

            // 长按：开始按间隔连点，直到松手。
            lock (_sync)
            {
                _state = PressState.Repeating;
            }

            var gapMs = Math.Max(5, _options.IntervalMs - _options.PressMs);
            while (_running)
            {
                bool stop;
                lock (_sync)
                {
                    stop = _released;
                }

                if (stop)
                {
                    break;
                }

                SendClick(isRight, _options.PressMs);

                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < gapMs)
                {
                    lock (_sync)
                    {
                        stop = _released;
                    }

                    if (stop || !_running)
                    {
                        break;
                    }

                    Thread.Sleep(4);
                }

                if (stop)
                {
                    break;
                }
            }

            lock (_sync)
            {
                _state = PressState.Idle;
                _released = false;
            }
        }
    }

    private void SendClick(bool right, int pressMs)
    {
        Interlocked.Increment(ref _clickCount);

        if (right)
        {
            mouse_event(MouseEventRightDown, 0, 0, 0, UIntPtr.Zero);
            if (pressMs > 0)
            {
                Thread.Sleep(pressMs);
            }

            mouse_event(MouseEventRightUp, 0, 0, 0, UIntPtr.Zero);
            return;
        }

        mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        if (pressMs > 0)
        {
            Thread.Sleep(pressMs);
        }

        mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _signal.Dispose();
    }
}
