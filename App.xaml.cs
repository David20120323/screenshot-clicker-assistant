using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ScreenshotClicker.Services;

namespace ScreenshotClicker;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\ScreenshotClicker_SingleInstance_2026";
    private const string ShowRequestEventName = @"Local\ScreenshotClicker_ShowRequest_2026";
    private const int SwShow = 5;
    private const int SwRestore = 9;

    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private Thread? _showListener;
    private volatile bool _listening;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // 单实例：再次双击启动时不再开第二个进程（多开会互相抢全局快捷键，导致快捷键全部失效），
        // 而是把已经在运行的那个窗口叫到前台；如果旧实例已经卡死/窗口显示不出来，就结束它重新启动。
        _instanceMutex = new Mutex(false, SingleInstanceMutexName);
        if (!TryAcquireMutex(0))
        {
            SignalExistingInstance();
            if (WaitForExistingInstanceOrRecover(6000))
            {
                ReleaseAndDisposeMutex();
                Shutdown();
                return;
            }

            if (!TryAcquireMutex(3500))
            {
                ReleaseAndDisposeMutex();
                Shutdown();
                return;
            }
        }

        _ownsMutex = true;
        base.OnStartup(e);
        StartShowRequestListener();

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private bool TryAcquireMutex(int timeoutMs)
    {
        try
        {
            return _instanceMutex != null && _instanceMutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            // 上一个实例异常结束遗留的互斥量：所有权已经归我们。
            return true;
        }
    }

    private void ReleaseAndDisposeMutex()
    {
        if (_ownsMutex)
        {
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch
            {
                // 忽略。
            }

            _ownsMutex = false;
        }

        try
        {
            _instanceMutex?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        _instanceMutex = null;
    }

    private static Process[] GetOtherInstances()
    {
        try
        {
            var currentId = Environment.ProcessId;
            var processName = Process.GetCurrentProcess().ProcessName;
            return Array.FindAll(Process.GetProcessesByName(processName), p => p.Id != currentId);
        }
        catch
        {
            return Array.Empty<Process>();
        }
    }

    /// <summary>第二个实例：通知已经在运行的那个实例把主窗口显示到前台。</summary>
    private static void SignalExistingInstance()
    {
        try
        {
            using var showEvent = EventWaitHandle.OpenExisting(ShowRequestEventName);
            showEvent.Set();
        }
        catch
        {
            // 旧版本没有事件通道，走下面的兜底。
        }

        try
        {
            foreach (var process in GetOtherInstances())
            {
                try
                {
                    var handle = process.MainWindowHandle;
                    if (handle != IntPtr.Zero)
                    {
                        ShowWindow(handle, SwRestore);
                        ShowWindow(handle, SwShow);
                        SetForegroundWindow(handle);
                    }
                }
                catch
                {
                    // 忽略单个进程的访问失败。
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            // 兜底失败也不影响退出。
        }
    }

    /// <summary>
    /// 等旧实例把主窗口显示出来（窗口可见且没有卡死）返回 true；
    /// 旧实例已退出、窗口一直显示不出来或卡死（已结束）时返回 false，由本次启动接管。
    /// 旧实例正在加载（还没建出窗口）时不会误杀，会等到超时。
    /// </summary>
    private static bool WaitForExistingInstanceOrRecover(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var others = GetOtherInstances();
            if (others.Length == 0)
            {
                return false;
            }

            var shown = false;
            foreach (var process in others)
            {
                try
                {
                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (IsHungAppWindow(handle))
                    {
                        AppLog.Write($"检测到旧实例（PID {process.Id}）无响应，正在结束旧实例并由本次启动接管。");
                        try
                        {
                            process.Kill();
                            process.WaitForExit(2500);
                        }
                        catch
                        {
                            // 结束失败则等超时后再处理。
                        }
                    }
                    else if (IsWindowVisible(handle))
                    {
                        shown = true;
                    }
                }
                catch
                {
                    // 忽略。
                }
                finally
                {
                    process.Dispose();
                }
            }

            if (shown)
            {
                return true;
            }

            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                AppLog.Write("检测到旧实例主窗口长时间未显示，结束旧实例后由本次启动接管。");
                KillOtherInstances();
                return false;
            }

            Thread.Sleep(150);
        }
    }

    private static void KillOtherInstances()
    {
        foreach (var process in GetOtherInstances())
        {
            try
            {
                process.Kill();
                process.WaitForExit(2500);
            }
            catch
            {
                // 忽略。
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private void StartShowRequestListener()
    {
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestEventName);
            _listening = true;
            _showListener = new Thread(() =>
            {
                while (_listening && _showEvent != null)
                {
                    try
                    {
                        if (!_showEvent.WaitOne(400))
                        {
                            continue;
                        }
                    }
                    catch
                    {
                        break;
                    }

                    if (!_listening)
                    {
                        break;
                    }

                    Dispatcher.BeginInvoke(new Action(BringMainWindowToFront));
                }
            })
            {
                IsBackground = true,
                Name = "SingleInstanceShowListener"
            };
            _showListener.Start();
        }
        catch
        {
            // 监听失败不影响主流程。
        }
    }

    private void BringMainWindowToFront()
    {
        if (MainWindow is not { } window)
        {
            return;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _listening = false;
        try
        {
            _showEvent?.Set();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _showEvent?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        _showEvent = null;
        ReleaseAndDisposeMutex();

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.WriteException("UI 线程未处理异常", e.Exception);
        MessageBox.Show(
            $"程序遇到异常：\n\n{e.Exception.Message}\n\n{e.Exception.StackTrace}",
            "截图自动点击助手",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            AppLog.WriteException($"非 UI 线程未处理异常（终止={e.IsTerminating}）", ex);
        }
        else
        {
            AppLog.Write($"非 UI 线程未处理异常：{e.ExceptionObject}");
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.WriteException("未观察到的任务异常", e.Exception);
        e.SetObserved();
    }
}