using System;
using System.Windows;
using System.Windows.Interop;

namespace TaskStack
{
    /// <summary>Shows on the taskbar where the icon being dragged will go: a line between two icons, or a tint over the one it would be grouped with.</summary>
    internal sealed class DropLine : Window
    {
        public DropLine()
        {
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Title = "TaskStack";
            ShowInTaskbar = ShowActivated = Focusable = IsHitTestVisible = false; Topmost = true;
            Width = Height = 1;
            Theme.Apply(this, Theme.TaskbarLight);
            SetResourceReference(BackgroundProperty, "Accent");
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | 0x20 | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
        }

        /// <summary>Shows it at a place in screen pixels, or hides it.</summary>
        public void At(Native.RECT? r, bool over = false)
        {
            Opacity = over ? 0.4 : 1;
            if (r == null) { if (IsVisible) Hide(); return; }
            if (!IsVisible) Show();
            var x = r.Value;
            Native.SetWindowPos(new WindowInteropHelper(this).Handle, (IntPtr)(-1), x.Left, x.Top, x.Right - x.Left, x.Bottom - x.Top, 0x10);
        }
    }
}
