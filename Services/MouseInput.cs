using System.Drawing;
using System.Runtime.InteropServices;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class MouseInput
{
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    private const uint KeyEventKeyUp = 0x0002;
    private const byte VirtualKeySpace = 0x20;

    // 合成点击的短等待：移动后稍等让目标接收悬停，按下/抬起之间保留极短间隔。
    // 之前固定 30ms+30ms 会让反应测试多出约 60ms，这里压缩到个位数毫秒。
    private const int MoveSettleMs = 5;
    private const int HoldMs = 10;
    private const int DoubleClickGapMs = 30;

    public static void Click(Point point, MouseAction action, int holdMs = HoldMs)
    {
        if (action == MouseAction.SpaceKey)
        {
            PressSpace(holdMs);
            return;
        }

        SetCursorPos(point.X, point.Y);
        Thread.Sleep(MoveSettleMs);

        switch (action)
        {
            case MouseAction.RightClick:
                mouse_event(MouseEventRightDown, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(Math.Max(0, holdMs));
                mouse_event(MouseEventRightUp, 0, 0, 0, UIntPtr.Zero);
                break;

            case MouseAction.DoubleClick:
                mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(HoldMs);
                mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(DoubleClickGapMs);
                mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(HoldMs);
                mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
                break;

            default:
                mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(Math.Max(0, holdMs));
                mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
                break;
        }
    }

    public static void PressSpace(int holdMs = HoldMs)
    {
        keybd_event(VirtualKeySpace, 0, 0, UIntPtr.Zero);
        Thread.Sleep(Math.Max(0, holdMs));
        keybd_event(VirtualKeySpace, 0, KeyEventKeyUp, UIntPtr.Zero);
    }
}
