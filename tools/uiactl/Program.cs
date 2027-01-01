using System.Runtime.InteropServices;
using System.Windows.Automation;

// 用法: uiactl <窗口标题片段> set <AutomationId> <value>
//       uiactl <窗口标题片段> invoke <AutomationId>
//       uiactl <窗口标题片段> find <AutomationId>
//       uiactl <窗口标题片段> doubleclick <x> <y>   (屏幕绝对坐标，真实鼠标事件)
//       uiactl <窗口标题片段> click <x> <y>
var titlePart = args[0];
var action = args[1];

AutomationElement? FindWindow()
{
    foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
    {
        if (w.Current.Name.Contains(titlePart)) return w;
    }
    return null;
}

switch (action)
{
    case "doubleclick":
    case "click":
    {
        var x = int.Parse(args[2]);
        var y = int.Parse(args[3]);
        Native.MoveCursor(x, y);
        Thread.Sleep(60);
        Native.Click();
        if (action == "doubleclick") { Thread.Sleep(90); Native.Click(); }
        Console.WriteLine(action + " ok @" + x + "," + y);
        return;
    }
    case "foreground":
    {
        var win = FindWindow() ?? throw new Exception($"window not found: {titlePart}");
        Native.SetForeground(Native.GetWindowHandle(win));
        Console.WriteLine("foreground ok");
        return;
    }
}

var automationId = args[2];
var value = args.Length > 3 ? args[3] : "";

var window = FindWindow() ?? throw new Exception($"window not found: {titlePart}");
var cond = new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
var el = window.FindFirst(TreeScope.Descendants, cond) ?? throw new Exception($"element not found: {automationId}");

switch (action)
{
    case "set":
        if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)) { ((ValuePattern)vp).SetValue(value); Console.WriteLine("set ok"); }
        else Console.WriteLine("no value pattern");
        break;
    case "toggle":
        if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tp)) { ((TogglePattern)tp).Toggle(); Console.WriteLine("toggle ok"); }
        else Console.WriteLine("no toggle pattern");
        break;
    case "invoke":
        if (el.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) { ((InvokePattern)ip).Invoke(); Console.WriteLine("invoke ok"); }
        else Console.WriteLine("no invoke pattern");
        break;
    default:
        Console.WriteLine("value=" + el.Current.Name);
        break;
}

static class Native
{
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static void SetForeground(IntPtr hWnd)
    {
        ShowWindow(hWnd, 9); // SW_RESTORE
        SetForegroundWindow(hWnd);
    }

    public static IntPtr GetWindowHandle(AutomationElement el)
    {
        var h = el.Current.NativeWindowHandle;
        return new IntPtr(h);
    }

    private const uint LEFTDOWN = 0x0002;
    private const uint LEFTUP = 0x0004;

    public static void MoveCursor(int x, int y) => SetCursorPos(x, y);

    public static void Click()
    {
        mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(30);
        mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }
}
