using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: mklnk <exe> <lnk> [description] [icon]");
    return 1;
}

var exe = Path.GetFullPath(args[0]);
var lnk = Path.GetFullPath(args[1]);
var desc = args.Length > 2 ? args[2] : "Go群控";
var icon = args.Length > 3 ? args[3] : exe;
var workDir = Path.GetDirectoryName(exe)!;

var clsid = new Guid("00021401-0000-0000-C000-000000000046"); // ShellLink
var t = Type.GetTypeFromCLSID(clsid)!;

var link = (IShellLinkW)Activator.CreateInstance(t)!;
link.SetPath(exe);
link.SetWorkingDirectory(workDir);
link.SetDescription(desc);
link.SetIconLocation(icon, 0);
((IPersistFile)link).Save(lnk, true);
Console.WriteLine($"created: {lnk}");

// 回读验证
var verify = (IShellLinkW)Activator.CreateInstance(t)!;
((IPersistFile)verify).Load(lnk, 0);
var sb = new StringBuilder(2048);
verify.GetPath(sb, sb.Capacity, out _, 0);
Console.WriteLine($"target: {sb}");
var wd = new StringBuilder(2048);
verify.GetWorkingDirectory(wd, wd.Capacity);
Console.WriteLine($"workdir: {wd}");
Console.WriteLine($"bytes: {new FileInfo(lnk).Length}");
return 0;

[ComImport]
[Guid("000214F9-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellLinkW
{
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, out WIN32_FIND_DATAW pfd, uint fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
    void GetHotKey(out short pwHotkey);
    void SetHotKey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
    void Resolve(IntPtr hwnd, uint fFlags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct WIN32_FIND_DATAW
{
    public uint dwFileAttributes;
    public long ftCreationTime;
    public long ftLastAccessTime;
    public long ftLastWriteTime;
    public uint nFileSizeHigh;
    public uint nFileSizeLow;
    public uint dwReserved0;
    public uint dwReserved1;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
}
