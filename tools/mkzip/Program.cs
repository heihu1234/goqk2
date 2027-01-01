using System.IO.Compression;
using System.Text;

// 避免 Windows 控制台默认编码导致中文文件名乱码
Console.OutputEncoding = Encoding.UTF8;

if (args.Length >= 2 && args[0] == "--check")
{
    using var z = ZipFile.OpenRead(Path.GetFullPath(args[1]));
    var names = z.Entries.Select(e => e.FullName).ToArray();
    var keys = new[]
    {
        "GoQK.exe", "adb.exe", "scrcpy-server", "ADBKeyboard.apk", "resources.pri",
        "使用说明.txt", "MainWindow.xaml.cs", "Go群控_被控端.apk", "LiveLink.cs", "AdbOps.cs"
    };
    foreach (var k in keys)
        Console.WriteLine($"{k}: {(names.Any(n => n.EndsWith(k, StringComparison.Ordinal)) ? "OK" : "MISSING")}");
    Console.WriteLine($"TOTAL={names.Length}");
    return 0;
}

if (args.Length >= 2 && args[0] == "--list")
{
    using var z = ZipFile.OpenRead(Path.GetFullPath(args[1]));
    foreach (var e in z.Entries) Console.WriteLine(e.FullName);
    Console.WriteLine($"TOTAL={z.Entries.Count}");
    return 0;
}

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: mkzip <sourceDir> <zipFile>  |  mkzip --list <zipFile>");
    return 1;
}

var source = Path.GetFullPath(args[0]);
var zip = Path.GetFullPath(args[1]);
if (!Directory.Exists(source)) { Console.Error.WriteLine($"source not found: {source}"); return 2; }
if (File.Exists(zip)) File.Delete(zip);

var parent = Path.GetDirectoryName(zip)!;
Directory.CreateDirectory(parent);

ZipFile.CreateFromDirectory(source, zip, CompressionLevel.Optimal, includeBaseDirectory: true,
    entryNameEncoding: Encoding.UTF8);

var info = new FileInfo(zip);
Console.WriteLine($"created: {zip}");
Console.WriteLine($"bytes: {info.Length}");
return 0;
