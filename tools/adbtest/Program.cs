using System.Diagnostics;

// 每隔 intervalMs 调一次 adb shell echo，打印 exit code 与输出
var adb = args.Length > 0 ? args[0] : "adb";
var serial = args.Length > 1 ? args[1] : "";
var rounds = args.Length > 2 ? int.Parse(args[2]) : 6;
var intervalMs = args.Length > 3 ? int.Parse(args[3]) : 2000;

for (var i = 0; i < rounds; i++)
{
    var code = -99;
    string output;
    try
    {
        using var p = new Process();
        p.StartInfo = new ProcessStartInfo(adb, serial.Length > 0 ? $"-s {serial} shell echo probe{i}" : "devices -l")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        p.Start();
        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        code = p.ExitCode;
        output = (so.Result + "|" + se.Result).Trim();
    }
    catch (Exception ex)
    {
        output = "EXC " + ex.Message;
    }
    Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} round={i} code={code} out=[{output}]");
    await Task.Delay(intervalMs);
}
