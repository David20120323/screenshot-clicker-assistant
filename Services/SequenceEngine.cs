using System.Drawing;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public sealed class SequenceEngine : IDisposable
{
    private const int SettleIdleMs = 400;
    private const int SettleHardMs = 2500;
    private const double MotionPercentThreshold = 0.5;

    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private TaskCompletionSource? _runDone;
    private bool _running;
    private bool _settling;
    private DateTime _settleIdleUntil;
    private DateTime _settleHardUntil;
    private DateTime _lastTrigger = DateTime.MinValue;

    public bool IsRunning => _running;
    public Task WaitForStopAsync() => _runDone?.Task ?? Task.CompletedTask;

    public event Action<string>? Log;
    public event Action? Stopped;

    public void Start(SequenceOptions options)
    {
        if (_running)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _runDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running = true;
        _settling = false;
        _lastTrigger = DateTime.MinValue;
        _thread = new Thread(() => Run(options, _cts.Token))
        {
            IsBackground = true,
            Name = "SequenceClicker"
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

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }

    private void Run(SequenceOptions options, CancellationToken token)
    {
        List<RegionState>? states = null;

        try
        {
            if (options.Points.Count == 0)
            {
                Log?.Invoke("没有可点击的点位，连点器停止。");
                return;
            }

            if (!options.TriggerOnRegionChange)
            {
                Log?.Invoke($"开始手动顺序连点，共 {options.Points.Count} 个点位，间隔 {options.IntervalMs} 毫秒。");
                while (!token.IsCancellationRequested)
                {
                    RunSequence(options, token);
                    Wait(token, options.IntervalMs);
                }
                return;
            }

            states = options.Regions
                .Where(r => r.Enabled)
                .Select(r => new RegionState { Bounds = r.Region })
                .ToList();

            if (states.Count == 0)
            {
                Log?.Invoke("没有勾选启用的监测区域，连点器停止。");
                return;
            }

            foreach (var state in states)
            {
                state.Baseline = ScreenCapture.Capture(state.Bounds);
            }

            BeginSettle();
            Log?.Invoke($"已记录 {states.Count} 个区域基准；区域变化后将按顺序点击 {options.Points.Count} 个点位。");

            while (!token.IsCancellationRequested)
            {
                var loopStart = DateTime.UtcNow;
                var anyTriggered = false;
                var anyMoving = false;
                var bestValue = 0.0;

                foreach (var state in states)
                {
                    using var current = ScreenCapture.Capture(state.Bounds);
                    ComputeChange(current, state.Baseline!, options, out var changed, out var value);

                    if (_settling)
                    {
                        if (state.LastFrame != null)
                        {
                            var motion = ScreenCapture.ChangedPixelRatio(
                                current, state.LastFrame, options.PixelThreshold);
                            if (motion >= MotionPercentThreshold)
                            {
                                anyMoving = true;
                            }
                        }

                        state.LastFrame?.Dispose();
                        state.LastFrame = (Bitmap)current.Clone();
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
                        foreach (var state in states)
                        {
                            state.Baseline?.Dispose();
                            state.Baseline = state.LastFrame;
                            state.LastFrame = null;
                        }

                        _settling = false;
                        Log?.Invoke("画面已稳定，等待下一次变化。");
                    }
                }
                else if (anyTriggered && DateTime.UtcNow - _lastTrigger >= TimeSpan.FromMilliseconds(options.CooldownMs))
                {
                    _lastTrigger = DateTime.UtcNow;
                    Log?.Invoke($"检测到区域变化（数值 {bestValue:F2}），开始执行顺序点击。");
                    RunSequence(options, token);
                    BeginSettle();
                    Log?.Invoke("顺序点击完成，等待页面稳定后再检测新变化。");
                }

                var elapsed = (DateTime.UtcNow - loopStart).TotalMilliseconds;
                Wait(token, Math.Max(0, options.DetectionIntervalMs - (int)elapsed));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke($"连点器异常：{ex.Message}");
        }
        finally
        {
            if (states != null)
            {
                foreach (var state in states)
                {
                    state.Baseline?.Dispose();
                    state.LastFrame?.Dispose();
                }
            }

            _running = false;
            Stopped?.Invoke();
            _runDone?.TrySetResult();
        }
    }

    private static void RunSequence(SequenceOptions options, CancellationToken token)
    {
        for (var i = 0; i < options.Points.Count && !token.IsCancellationRequested; i++)
        {
            MouseInput.Click(options.Points[i], options.MouseAction, options.PressDurationMs);
            if (i < options.Points.Count - 1)
            {
                Wait(token, options.IntervalMs);
            }
        }
    }

    private void BeginSettle()
    {
        var now = DateTime.UtcNow;
        _settling = true;
        _settleIdleUntil = now.AddMilliseconds(SettleIdleMs);
        _settleHardUntil = now.AddMilliseconds(SettleHardMs);
    }

    private static void Wait(CancellationToken token, int milliseconds)
    {
        if (milliseconds <= 0)
        {
            return;
        }

        token.WaitHandle.WaitOne(milliseconds);
    }

    private static void ComputeChange(
        Bitmap current, Bitmap baseline, SequenceOptions options,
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

    private sealed class RegionState
    {
        public required Rectangle Bounds { get; init; }
        public Bitmap? Baseline { get; set; }
        public Bitmap? LastFrame { get; set; }
    }
}
