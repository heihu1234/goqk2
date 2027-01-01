using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class Program
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmdShow);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowTitle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder name, int count);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private static int Main(string[] args)
    {
        var output = args.Length > 0 ? args[0] : "shot.png";
        var match = args.Length > 1 ? args[1] : null;
        var usePrint = args.Length > 2 && args[2] == "print";

        var rect = new Rectangle(0, 0, 0, 0);
        var target = IntPtr.Zero;

        if (!string.IsNullOrWhiteSpace(match) && match.StartsWith("region=", StringComparison.OrdinalIgnoreCase))
        {
            var parts = match[7..].Split(',');
            if (parts.Length == 4)
            {
                rect = new Rectangle(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]));
                usePrint = false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(match))
        {
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                var sb = new StringBuilder(512);
                GetWindowTextW(hWnd, sb, sb.Capacity);
                if (sb.ToString().Contains(match, StringComparison.OrdinalIgnoreCase))
                {
                    target = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (target == IntPtr.Zero)
            {
                Console.WriteLine($"window not found: {match}");
                return 2;
            }

            ShowWindow(target, 9);
            SetForegroundWindow(target);
            Thread.Sleep(700);

            var r = new RECT();
            const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
            if (DwmGetWindowAttribute(target, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<RECT>()) != 0)
                GetWindowRect(target, out r);
            rect = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        if (rect.Width <= 0 || rect.Height <= 0)
        {
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            rect = bounds;
        }

        using var bitmap = new Bitmap(rect.Width, rect.Height);
        if (usePrint && target != IntPtr.Zero)
        {
            // WinUI 3 的内容位于子站点窗口，父窗口 PrintWindow 抓不到，需要逐个尝试子窗口
            var child = FindWindowEx(target, IntPtr.Zero, null, null);
            var printed = false;
            var index = 0;
            while (child != IntPtr.Zero && index < 8)
            {
                var sb = new StringBuilder(256);
                GetClassNameW(child, sb, sb.Capacity);
                var cls = sb.ToString();

                if (GetWindowRect(child, out var cr))
                {
                    var cw = cr.Right - cr.Left;
                    var ch = cr.Bottom - cr.Top;
                    if (cw > 100 && ch > 100)
                    {
                        using var childBmp = new Bitmap(cw, ch);
                        using (var g2 = Graphics.FromImage(childBmp))
                        {
                            var hdc2 = g2.GetHdc();
                            var ok2 = PrintWindow(child, hdc2, 2);
                            g2.ReleaseHdc(hdc2);
                            Console.WriteLine($"child[{index}] cls={cls} rect={cw}x{ch} print={ok2}");
                            if (ok2)
                            {
                                using var g3 = Graphics.FromImage(bitmap);
                                g3.DrawImage(childBmp, cr.Left - rect.X, cr.Top - rect.Y);
                                printed = true;
                            }
                        }
                    }
                }

                child = FindWindowEx(target, child, null, null);
                index++;
            }

            if (!printed)
            {
                using var graphics = Graphics.FromImage(bitmap);
                var hdc = graphics.GetHdc();
                var ok = PrintWindow(target, hdc, 2);
                graphics.ReleaseHdc(hdc);
                Console.WriteLine($"printwindow(parent) ok={ok}");
            }
        }
        else
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, rect.Size);
        }

        bitmap.Save(output, ImageFormat.Png);
        Console.WriteLine($"saved {output} {bitmap.Width}x{bitmap.Height} at {rect.X},{rect.Y}");
        return 0;
    }
}
