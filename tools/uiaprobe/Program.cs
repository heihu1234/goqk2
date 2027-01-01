using System.Windows.Automation;

internal static class Program
{
    private static int Main(string[] args)
    {
        var match = args.Length > 0 ? args[0] : "Go群控";
        var depth = args.Length > 1 ? int.Parse(args[1]) : 3;
        var full = args.Length > 2 && args[2] == "full";

        AutomationElement root = null;
        foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            try
            {
                var name = w.Current.Name;
                if (name != null && name.Contains(match, StringComparison.OrdinalIgnoreCase))
                {
                    root = w;
                    break;
                }
            }
            catch { }
        }

        if (root == null)
        {
            Console.WriteLine($"window not found: {match}");
            return 2;
        }

        var rect = root.Current.BoundingRectangle;
        Console.WriteLine($"WINDOW '{root.Current.Name}' class={root.Current.ClassName} rect={rect.X},{rect.Y},{rect.Width}x{rect.Height}");
        Dump(root, 0, depth, full);
        return 0;
    }

    private static void Dump(AutomationElement element, int level, int maxDepth, bool full)
    {
        if (level > maxDepth) return;

        AutomationElementCollection children;
        try { children = element.FindAll(TreeScope.Children, Condition.TrueCondition); }
        catch { return; }

        foreach (AutomationElement child in children)
        {
            string name = "", type = "", cls = "", id = "";
            try
            {
                name = child.Current.Name ?? "";
                type = child.Current.ControlType?.ProgrammaticName ?? "";
                cls = child.Current.ClassName ?? "";
                id = child.Current.AutomationId ?? "";
            }
            catch { continue; }

            var r = child.Current.BoundingRectangle;
            var text = (full ? name : (name.Length > 40 ? name[..40] + "…" : name)).Replace("\r", " ").Replace("\n", " ");
            Console.WriteLine($"{new string(' ', level * 2)}[{type.Replace("ControlType.", "")}] '{text}' cls={cls} id={id} rect={r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}");
            Dump(child, level + 1, maxDepth, full);
        }
    }
}
