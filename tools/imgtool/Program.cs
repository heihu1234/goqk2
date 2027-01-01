using System.Drawing;
using System.Drawing.Imaging;

// 用法: imgtool <src> <dst> [width] —— 等比缩放，默认宽 360
var srcPath = args[0];
var dstPath = args[1];
var width = args.Length > 2 ? int.Parse(args[2]) : 360;

using var src = Image.FromFile(srcPath);
var h = (int)(src.Height * width / (double)src.Width);
using var bmp = new Bitmap(width, h);
using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, width, h);
bmp.Save(dstPath, ImageFormat.Png);
Console.WriteLine($"saved {dstPath} {width}x{h}");
