using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ScreenshotClicker.Windows;

public partial class PreClickHintWindow : Window
{
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point pt);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    private const uint GaRoot = 2;
    private int _remaining;
    private readonly bool _afterTrigger;

    public event Action? CancelRequested;

    public PreClickHintWindow(int total, bool afterTrigger = false)
    {
        InitializeComponent();
        _remaining = total;
        _afterTrigger = afterTrigger;
        UpdateText(total);

        var work = SystemParameters.WorkArea;
        const double hintWidth = 340;
        Left = work.Left + (work.Width - hintWidth) / 2;
        Top = work.Top + 24;
    }

    public int Decrement()
    {
        _remaining = Math.Max(0, _remaining - 1);
        UpdateText(_remaining);
        return _remaining;
    }

    private void UpdateText(int remaining)
    {
        if (remaining > 0)
        {
            HintText.Text = _afterTrigger
                ? $"自动点击已完成，请在目标界面手动点击，剩余 {remaining} 次。\n这些点击造成的画面变化会被忽略；点完后继续等待下一次真实变化。"
                : $"请在目标界面手动点击，剩余 {remaining} 次。\n这些点击造成的画面变化不会被触发；点完后自动开始检测。";
        }
        else
        {
            HintText.Text = _afterTrigger
                ? "已完成，正在等待页面稳定并继续监测…"
                : "已完成，正在记录基准画面…";
        }
    }

    /// <summary>判断屏幕坐标处的顶层窗口是否就是本提示窗（用于忽略点“取消”的点击）。</summary>
    public bool IsPointOver(System.Drawing.Point screenPoint)
    {
        var pt = new Point { X = screenPoint.X, Y = screenPoint.Y };
        var hWnd = WindowFromPoint(pt);
        if (hWnd == IntPtr.Zero)
        {
            return false;
        }

        var root = GetAncestor(hWnd, GaRoot);
        var handle = new WindowInteropHelper(this).Handle;
        return root == handle;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelRequested?.Invoke();
    }
}
