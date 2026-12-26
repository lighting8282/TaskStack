using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskStack
{
    /// <summary>Reads app icons from the shell, draws group icons and writes .ico files.</summary>
    internal static class Icons
    {
        private static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 256 };

        /// <summary>The icon Windows shows for a path or shell:AppsFolder item, or null.</summary>
        public static BitmapSource Shell(string parsingName, int size)
        {
            if (size <= 48) return ShellRaw(parsingName, size);
            // Above 48px Windows puts icons with no large version in a drawn frame. Scale the 48px one instead.
            var big = ShellRaw(parsingName, 256);
            if (big == null || IsFramedSmallIcon(big)) big = ShellRaw(parsingName, 48);
            return big == null ? null : Draw(size, dc => dc.DrawImage(big, Fit(big, new Rect(0, 0, size, size))));
        }

        /// <summary>True when nothing is drawn between the outer edge and the middle.</summary>
        private static bool IsFramedSmallIcon(BitmapSource b)
        {
            int n = b.PixelWidth;
            if (n != 256 || b.PixelHeight != n) return false;
            var px = new byte[n * n * 4];
            b.CopyPixels(px, n * 4, 0);
            for (int y = 8; y < n - 8; y++)
                for (int x = 8; x < n - 8; x++)
                    if ((x < 96 || x >= 160 || y < 96 || y >= 160) && px[(y * n + x) * 4 + 3] > 8) return false;
            return true;
        }

        private static BitmapSource ShellRaw(string parsingName, int size)
        {
            if (string.IsNullOrEmpty(parsingName)) return null;
            var iid = typeof(Native.IShellItemImageFactory).GUID;
            if (Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var o) < 0) return null;
            try
            {
                // 4 = icon only, never a thumbnail of the file's contents.
                if (((Native.IShellItemImageFactory)o).GetImage(new Native.SIZE { W = size, H = size }, 4, out var hbmp) < 0) return null;
                try { return FromHBitmap(hbmp); } finally { Native.DeleteObject(hbmp); }
            }
            finally { Marshal.ReleaseComObject(o); }
        }

        public static BitmapSource For(Member m, int size) =>
            (Repair.IsMissing(m) && Shortcuts.SavedIcon(m) is string saved ? LoadPicture(saved, size) : null) ??
            FromProgram(m, size) ?? Shell(m.Launch, size) ?? Shell(m.Exe != null && !m.Exe.Contains("*") ? m.Exe : null, size) ?? Fallback(m.Name, size);

        /// <summary>
        /// Reads the icon straight from the program's file. The shell caches icons by path, so after an
        /// update in place it would keep handing back the old one.
        /// </summary>
        private static BitmapSource FromProgram(Member m, int size)
        {
            int index = 0;
            var file = m.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcuts.IconSource(m.Launch, out index)
                : m.Exe != null && m.Launch.IndexOf("shell:", StringComparison.OrdinalIgnoreCase) != 0 ? Repair.Existing(m.Exe) : null;
            if (file == null || !File.Exists(file)) return null;
            if (Native.PrivateExtractIcons(file, index, size, size, out var icon, out _, 1, 0) != 1 || icon == IntPtr.Zero) return null;
            try
            {
                var b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                b.Freeze();
                return b;
            }
            finally { Native.DestroyIcon(icon); }
        }

        // Read the pixels ourselves: WPF's own HBITMAP conversion loses the alpha channel.
        private static BitmapSource FromHBitmap(IntPtr hbmp)
        {
            if (Native.GetObject(hbmp, Marshal.SizeOf<Native.BITMAP>(), out var bm) == 0 || bm.Width <= 0) return null;
            int w = bm.Width, h = Math.Abs(bm.Height), stride = w * 4;
            var info = new Native.BITMAPINFOHEADER { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
            var px = new byte[stride * h];
            var dc = Native.GetDC(IntPtr.Zero);
            try { if (Native.GetDIBits(dc, hbmp, 0, (uint)h, px, ref info, 0) == 0) return null; }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }

            bool anyAlpha = false;
            for (int i = 3; i < px.Length && !anyAlpha; i += 4) anyAlpha = px[i] != 0;
            if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, stride);
            src.Freeze();
            return src;
        }

        /// <summary>A lettered tile for things with no icon of their own.</summary>
        private static BitmapSource Fallback(string name, int size) => Draw(size, dc =>
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x64, 0x72)), null, new Rect(0, 0, size, size));
            var letter = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim().Substring(0, 1).ToUpperInvariant();
            var text = new FormattedText(letter, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size * 0.6, Brushes.White, 1.0);
            dc.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2));
        });

        /// <summary>The group's icon: a custom picture, or up to four of its apps' icons.</summary>
        public static BitmapSource ForGroup(Group g, int size)
        {
            if (g.CustomIcon != null)
            {
                var custom = LoadPicture(g.CustomIcon, size);
                if (custom != null) return Draw(size, dc => dc.DrawImage(custom, Fit(custom, new Rect(0, 0, size, size))));
            }
            int n = Math.Min(4, g.Members.Count);
            if (n == 0) return Draw(size, dc =>
            {
                double t = Math.Max(1, size / 16.0), cell = (size - 3 * t) / 2;
                var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)), t);
                foreach (var r in Cells(size, 4)) { var q = r; q.Inflate(-t, -t); dc.DrawRectangle(null, pen, q); }
            });
            var cells = Cells(size, n);
            return Draw(size, dc =>
            {
                for (int i = 0; i < n; i++)
                {
                    var img = For(g.Members[i], Math.Max(16, (int)cells[i].Width));
                    dc.DrawImage(img, Fit(img, cells[i]));
                }
            });
        }

        // Whole-pixel cells so the small taskbar sizes stay sharp.
        private static Rect[] Cells(int size, int n)
        {
            if (n == 1) return new[] { new Rect(0, 0, size, size) };
            if (n == 2)
            {
                double big = Math.Round(size * 0.625);
                return new[] { new Rect(0, 0, big, big), new Rect(size - big, size - big, big, big) };
            }
            double gap = Math.Max(1, Math.Round(size / 16.0));
            double cell = Math.Floor((size - gap) / 2), far = size - cell;
            return new[] { new Rect(0, 0, cell, cell), new Rect(far, 0, cell, cell), new Rect(0, far, cell, cell), new Rect(far, far, cell, cell) };
        }

        private static Rect Fit(BitmapSource img, Rect box)
        {
            double k = Math.Min(box.Width / img.PixelWidth, box.Height / img.PixelHeight);
            double w = img.PixelWidth * k, h = img.PixelHeight * k;
            return new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
        }

        private static BitmapSource Draw(int size, Action<DrawingContext> paint)
        {
            var v = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.Fant);
            using (var dc = v.RenderOpen()) paint(dc);
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(v);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Loads a picture file, picking the best frame of an .ico. Null if it isn't a picture.</summary>
        public static BitmapSource LoadPicture(string path, int size)
        {
            try
            {
                using (var s = File.OpenRead(path))
                {
                    var dec = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    return dec.Frames.Where(f => f.PixelWidth >= size).OrderBy(f => f.PixelWidth).FirstOrDefault()
                        ?? dec.Frames.OrderByDescending(f => f.PixelWidth).First();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is FileFormatException || ex is ArgumentException || ex is COMException)
            { return null; }
        }

        public static void WriteIco(string file, Func<int, BitmapSource> render)
        {
            var frames = IcoSizes.Select(s => new { Size = s, Data = s == 256 ? Png(render(s)) : Dib(render(s)) }).ToList();
            using (var w = new BinaryWriter(File.Create(file)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)frames.Count);
                int offset = 6 + 16 * frames.Count;
                foreach (var f in frames)
                {
                    w.Write((byte)f.Size); w.Write((byte)f.Size); // 256 is stored as 0
                    w.Write((short)0); w.Write((short)1); w.Write((short)32);
                    w.Write(f.Data.Length); w.Write(offset);
                    offset += f.Data.Length;
                }
                foreach (var f in frames) w.Write(f.Data);
            }
        }

        private static byte[] Png(BitmapSource b)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(b));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }

        private static byte[] Dib(BitmapSource b)
        {
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            int n = c.PixelWidth, stride = n * 4, maskStride = (n + 31) / 32 * 4;
            var px = new byte[stride * n];
            c.CopyPixels(px, stride, 0);
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
                w.Write(0); w.Write(px.Length + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = n - 1; y >= 0; y--) w.Write(px, y * stride, stride);
                for (int y = n - 1; y >= 0; y--)
                {
                    var row = new byte[maskStride];
                    for (int x = 0; x < n; x++) if (px[y * stride + x * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                    w.Write(row);
                }
                return ms.ToArray();
            }
        }
    }
}
