using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace TsubameViewer.Views.Helpers;

internal static class PointerCursorHelper
{
    static readonly IntPtr ArrowCursor = LoadCursor(IntPtr.Zero, new IntPtr(32512));

    public static void Hide() => SetCursor(IntPtr.Zero);

    public static void ShowArrow()
    {
        if (ArrowCursor == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        SetCursor(ArrowCursor);
    }

    public static bool IsPointerOverWindow(AppWindow window)
    {
        if (!GetCursorPos(out var cursorPosition))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        PointInt32 position = window.Position;
        SizeInt32 size = window.Size;
        return cursorPosition.X >= position.X
            && cursorPosition.X < position.X + size.Width
            && cursorPosition.Y >= position.Y
            && cursorPosition.Y < position.Y + size.Height;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool GetCursorPos(out PointInt32 lpPoint);
}