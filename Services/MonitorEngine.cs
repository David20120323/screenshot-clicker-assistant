using System.Diagnostics;
using System.Drawing;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public sealed class MonitorEngine : IDisposable
{
    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private TaskCompletionSource? _runDone;
    private DateTime _lastClick = DateTime.MinValue;
    private bool _running;

    // 点击回声抑制：点击（含开始前点击、自动点击、在本工具窗口内点击）后进入稳定期。
    // 稳定期内用相邻帧判断画面是否还在变化，并持续刷新基准、不触发点击；
    // 画面稳定一段时间（或达到硬上限）后才恢复检测，确保“点击引起的变化”不算。
    private bool _settling;
    private DateTime _settleIdleUntil;
    private DateTime _settleHardUntil;
    private ManualResetEventSlim? _manualClickGate;
    private const int SettleIdleMs = 400;
    private const int SettleHardMs = 2500;
    private const double MotionPercentThreshold = 0.5;

    // Chrome 小恐龙：60fps 下速度约从 6px/帧线性增加到 13px/帧。
    // 检测区额外前移距离按约 250ms 反应距离计算，避免高速时障碍物进入太晚。
    private const double DinoStartSpeed = 6.0;
    private const double DinoMaxSpeed = 13.0;
    private const double DinoAccelerationPerFrame = 0.001;
    private const double DinoFps = 60.0;
    private const double DinoReactionSeconds = 0.25;

    public event Action<int, int>? ManualClicksRequested;

    public void CompleteManualClicks()
    {
        try
        {
            _manualClickGate?.Set();
        }
        catch (ObjectDisposedException)
        {
            // 停止/取消与完成回调竞争时，门闩可能已经释放，忽略即可。
        }
    }

    public bool IsRunning => _running;

    /// <summary>本轮是否因“只触发一次”完成自动停止。</summary>
    public bool CompletedOnce { get; private set; }

    /// <summary>当前一轮监测完全结束（线程退出、资源释放）后完成。</summary>
    public Task WaitForStopAsync() => _runDone?.Task ?? Task.CompletedTask;

    public event Action<string>? Log;
    public event Action? Stopped;

    public void Start(MonitorOptions options)
    {
        if (_running)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _runDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastClick = DateTime.MinValue;
        _settling = false;
        CompletedOnce = false;
        _running = true;
        _thread = new Thread(() => Run(options, _cts.Token))
        {
            IsBackground = true,
            Name = "ScreenMonitor"
        };
        _thread.Start();
    }

    public void Stop()
    {
        if (!_running)
        {
            return;
        }

        _cts?.Cancel();
        _running = false;
    }

    /// <summary>检测运行中，用户在本工具窗口内点击时调用：进入稳定期，忽略该点击引起的变化。</summary>
    public void NotifyUiClick()
    {
        if (!_running)
        {
            return;
        }

        BeginSettle();
    }

    private void BeginSettle()
    {
        var now = DateTime.UtcNow;
        _settling = true;
        _settleIdleUntil = now.AddMilliseconds(SettleIdleMs);
        _settleHardUntil = now.AddMilliseconds(SettleHardMs);
    }

    /// <summary>
    /// 高精度等待：较长时间用内核等待，最后约 2ms 自旋，避免 Windows 默认 15.6ms 定时器粒度。
    /// </summary>
    private static void WaitPrecise(CancellationToken token, int milliseconds)
    {
        if (milliseconds <= 0)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        const int coarseMarginMs = 2;

        while (true)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            var remaining = milliseconds - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                return;
            }

            if (remaining > coarseMarginMs)
            {
                token.WaitHandle.WaitOne(remaining - coarseMarginMs);
            }
            else
            {
                Thread.SpinWait(20);
            }
        }
    }

    private sealed class TargetState
    {
        public required Rectangle OriginalBounds;
        public Rectangle Bounds;
        public Bitmap? Baseline;
        public Bitmap? LastFrame;
    }

    private void Run(MonitorOptions options, CancellationToken token)
    {
        var states = new List<TargetState>();
        try
        {
            Log?.Invoke("监测已开始。");

            foreach (var region in options.Regions.Where(r => r.Enabled))
            {
                states.Add(new TargetState
                {
                    OriginalBounds = region.Region,
                    Bounds = region.Region
                });
            }

            if (states.Count == 0)
            {
                Log?.Invoke("没有勾选启用的监测区域，监测停止。");
                return;
            }

            foreach (var t in states)
            {
                t.Baseline = ScreenCapture.Capture(t.Bounds);
            }

            BeginSettle();
            Log?.Invoke($"已记录 {states.Count} 个区域基准；点击引起的变化将被忽略，画面稳定后再检测新变化。");

            var startTime = DateTime.UtcNow;
            var lastDinoOffset = -1;

            while (!token.IsCancellationRequested)
            {
                var loopStart = DateTime.UtcNow;
                var anyTriggered = false;

                if (options.DinoAutoShiftEnabled)
                {
                    var elapsedSeconds = (DateTime.UtcNow - startTime).TotalSeconds;
                    var offset = (int)Math.Round(GetDinoReactionOffset(elapsedSeconds));

                    var screen = ScreenCapture.VirtualScreenBounds();

                    foreach (var t in states)
                    {
                        var maxX = screen.Right - t.OriginalBounds.Width;
                        var newX = Math.Min(t.OriginalBounds.X + offset, maxX);
                        if (newX == t.Bounds.X)
                        {
                            continue;
                        }

                        t.Bounds = new Rectangle(
                            newX,
                            t.OriginalBounds.Y,
                            t.OriginalBounds.Width,
                            t.OriginalBounds.Height);

                        // 区域移动后，旧基准的坐标和内容都不再对应；用当前画面重建基准。
                        t.Baseline?.Dispose();
                        t.Baseline = ScreenCapture.Capture(t.Bounds);
                        t.LastFrame?.Dispose();
                        t.LastFrame = null;
                    }

                    if (offset / 10 != lastDinoOffset / 10)
                    {
                        lastDinoOffset = offset;
                        Log?.Invoke($"恐龙加速跟随：检测区已右移 {offset}px。");
                    }
                }
                var bestValue = 0.0;
                var anyMoving = false;

                foreach (var t in states)
                {
                    using var current = ScreenCapture.Capture(t.Bounds);

                    if (t.Baseline == null)
                    {
                        t.Baseline = (Bitmap)current.Clone();
                        t.LastFrame?.Dispose();
                        t.LastFrame = (Bitmap)current.Clone();
                        continue;
                    }

                    ComputeChange(current, t.Baseline, options, out var changed, out var value);

                    if (_settling)
                    {
                        // 用相邻帧判断页面是否仍在切换/动画；稳定期内不触发。
                        if (t.LastFrame != null)
                        {
                            var motion = ScreenCapture.ChangedPixelRatio(
                                current, t.LastFrame, options.PixelThreshold);
                            if (motion >= MotionPercentThreshold)
                            {
                                anyMoving = true;
                            }
                        }

                        t.LastFrame?.Dispose();
                        t.LastFrame = (Bitmap)current.Clone();
                    }
                    else if (changed)
                    {
                        anyTriggered = true;
                        if (value > bestValue)
                        {
                            bestValue = value;
                        }
                    }
                }

                if (_settling)
                {
                    var now = DateTime.UtcNow;
                    if (anyMoving)
                    {
                        _settleIdleUntil = now.AddMilliseconds(SettleIdleMs);
                    }

                    if (now >= _settleIdleUntil || now >= _settleHardUntil)
                    {
                        // 稳定期结束：把最后一帧固化为基准，之后只响应真正的新变化。
                        foreach (var t in states)
                        {
                            t.Baseline?.Dispose();
                            t.Baseline = t.LastFrame;
                            t.LastFrame = null;
                        }

                        _settling = false;
                        Log?.Invoke("画面已稳定，开始检测新变化。");
                    }
                }
                else if (anyTriggered)
                {
                    var cooldown = TimeSpan.FromMilliseconds(options.CooldownMs);
                    if (DateTime.UtcNow - _lastClick >= cooldown)
                    {
                        MouseInput.Click(options.ClickPoint, options.MouseAction, options.PressDurationMs);
                        _lastClick = DateTime.UtcNow;
                        var actionText = options.MouseAction == MouseAction.SpaceKey ? "已按下空格键" : "已点击目标位置";
                        Log?.Invoke($"检测到变化（数值 {bestValue:F2}），{actionText}。");

                        if (options.RepeatMode == RepeatMode.Once)
                        {
                            CompletedOnce = true;
                            BeginSettle();
                            Log?.Invoke("已完成单次触发，监测自动停止并恢复主窗口。");
                            break;
                        }

                        if (options.RepeatMode == RepeatMode.NewChange && options.PostClickCount > 0)
                        {
                            if (options.PostTriggerBehavior == PostTriggerBehavior.AutoClick)
                            {
                                Log?.Invoke($"触发后自动补点 {options.PostClickCount} 次。");
                                for (var i = 1; i <= options.PostClickCount && !token.IsCancellationRequested; i++)
                                {
                                    MouseInput.Click(options.ClickPoint, options.MouseAction, options.PressDurationMs);
                                    Log?.Invoke($"触发后补点 {i}/{options.PostClickCount}。");
                                    token.WaitHandle.WaitOne(options.PreClickIntervalMs);
                                }
                            }
                            else if (options.PostTriggerBehavior == PostTriggerBehavior.WaitManual)
                            {
                                Log?.Invoke($"等待手动点击 {options.PostClickCount} 次后进入下一轮。");
                                using var gate = new ManualResetEventSlim(false);
                                _manualClickGate = gate;
                                ManualClicksRequested?.Invoke(options.PostClickCount, options.PreClickIntervalMs);
                                gate.Wait(token);
                                _manualClickGate = null;

                                if (token.IsCancellationRequested)
                                {
                                    break;
                                }

                                Log?.Invoke("手动点击完成，等待页面稳定后继续监测。");
                            }
                        }

                        BeginSettle();
                        Log?.Invoke("本次点击引起的变化将被忽略，画面稳定后再检测新变化。");
                    }
                }

                var elapsed = (DateTime.UtcNow - loopStart).TotalMilliseconds;
                var waitMs = Math.Max(0, options.IntervalMs - (int)elapsed);
                WaitPrecise(token, waitMs);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke($"监测异常：{ex.Message}");
        }
        finally
        {
            _running = false;
            foreach (var t in states)
            {
                t.Baseline?.Dispose();
                t.LastFrame?.Dispose();
            }

            Stopped?.Invoke();
            _runDone?.TrySetResult();
        }
    }

    private static double GetDinoReactionOffset(double elapsedSeconds)
    {
        var frames = elapsedSeconds * DinoFps;
        var speed = Math.Min(
            DinoMaxSpeed,
            DinoStartSpeed + frames * DinoAccelerationPerFrame);

        // 速度越快，同样反应时间内障碍物移动距离越长；以初始速度对应的距离为基准。
        return (speed - DinoStartSpeed) * DinoFps * DinoReactionSeconds;
    }

    private static void ComputeChange(
        Bitmap current, Bitmap baseline, MonitorOptions options,
        out bool changed, out double value)
    {
        if (options.Mode == DetectionMode.ColorChange)
        {
            value = ScreenCapture.AverageColorDifference(current, baseline);
            changed = value >= options.Threshold;
        }
        else
        {
            value = ScreenCapture.ChangedPixelRatio(current, baseline, options.PixelThreshold);
            changed = value >= options.Threshold;
        }
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
