using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace XtMapper.Windows;

/// <summary>
/// Native child surface used to host the display-only scrcpy window inside WPF.
/// The scrcpy process remains responsible for decoding and rendering its video.
/// </summary>
public sealed class MirrorWindowHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const long WS_POPUP = 0x80000000L;
    private const int GWL_STYLE = -16;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private IntPtr _hostWindow;
    private IntPtr _mirrorWindow;
    private int _width = 1;
    private int _height = 1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName,
        int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hostWindow = CreateWindowEx(0, "STATIC", "XtMapperMirrorHost", WS_CHILD | WS_VISIBLE,
            0, 0, 1, 1, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hostWindow == IntPtr.Zero)
            throw new InvalidOperationException("Não foi possível criar a superfície nativa do espelhamento.");
        return new HandleRef(this, _hostWindow);
    }

    public bool Attach(IntPtr mirrorWindow)
    {
        if (_hostWindow == IntPtr.Zero || mirrorWindow == IntPtr.Zero) return false;
        Detach();
        var style = GetWindowLongPtr64(mirrorWindow, GWL_STYLE).ToInt64();
        style = (style & ~WS_POPUP) | WS_CHILD | WS_VISIBLE;
        SetWindowLongPtr64(mirrorWindow, GWL_STYLE, new IntPtr(style));
        SetParent(mirrorWindow, _hostWindow);
        _mirrorWindow = mirrorWindow;
        ResizeChildren();
        return true;
    }

    public void Detach()
    {
        if (_mirrorWindow == IntPtr.Zero) return;
        try { SetParent(_mirrorWindow, IntPtr.Zero); } catch { }
        _mirrorWindow = IntPtr.Zero;
    }

    public bool IsCursorInsideMirror()
    {
        if (_mirrorWindow == IntPtr.Zero || !GetCursorPos(out var point) ||
            !GetWindowRect(_mirrorWindow, out var rect)) return false;
        return point.X >= rect.Left && point.X < rect.Right &&
               point.Y >= rect.Top && point.Y < rect.Bottom;
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        _width = Math.Max(1, (int)Math.Round(rcBoundingBox.Width));
        _height = Math.Max(1, (int)Math.Round(rcBoundingBox.Height));
        ResizeChildren();
    }

    private void ResizeChildren()
    {
        if (_hostWindow != IntPtr.Zero) MoveWindow(_hostWindow, 0, 0, _width, _height, true);
        if (_mirrorWindow != IntPtr.Zero)
            SetWindowPos(_mirrorWindow, IntPtr.Zero, 0, 0, _width, _height,
                SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        Detach();
        if (_hostWindow != IntPtr.Zero) DestroyWindow(_hostWindow);
        _hostWindow = IntPtr.Zero;
    }
}
