# Go群控 v2 · 主控端（WinUI 3）

多台 Android 手机投屏 + 群控桌面程序。一台电脑控制多台手机：实时投屏、同步点击/滑动/文字、批量装应用、批量推文件、话术分发、直播链接直达、录制回放、自动化脚本。

- 投屏：scrcpy 3.3.1 协议（H.264 推流，15-30fps），失败自动降级截图兼容模式（1-2fps）
- 群控：开关一开，点一台 = 所有设备一起点；双击卡片进入单设备独立控制
- 自动化：DSL 脚本（启动应用 / 点击 / 滑动 / 文字 / 等待 / 直播间链接），支持循环与定时
- 批量：安装 APK / 卸载 / 清数据 / 文件分发 / 话术轮流分发 / 录制动作回放

## 构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) + Windows 10/11 x64。

```powershell
dotnet publish src/GoQK.Client/GoQK.Client.csproj -c Release -o publish
```

自包含发布，产出目录直接运行 `GoQK.exe`，无需安装 .NET / Windows App SDK 运行时。

## 目录结构

```
src/GoQK.Client/      主程序（WinUI 3，C#）
  Core/               adb 封装、scrcpy 会话、H.264 解码渲染、输入同步、直播链接解析、任务引擎
  Controls/           设备卡片控件
  Assets/tools/       内置 adb.exe、scrcpy-server
tools/                开发辅助工具（UIA 探测、截图、快捷方式生成、zip 打包等）
```

## 使用

1. 手机开启「开发者选项 → USB 调试」，插数据线（或无线 ADB 配对）
2. 启动 `GoQK.exe`，点「扫描设备」
3. 双击设备卡片 → 单设备独立控制；开「同步群控」→ 全部设备联动
4. 顶栏「批量功能」→ 应用管理 / 文件分发 / 话术分发 / 录制回放 / 自动化任务 / 直播链接

### 直播链接直达

粘贴抖音 / 快手 / B 站等直播链接（支持分享文案、短链），一键在所有设备打开对应直播间。
优先走 App 深链直达（`bilibili://live/`、`snssdk1128://live`、`kwai://live/play/`），失败退回网页 / 浏览器。

### 中文输入

首次发送中文时自动安装 [ADBKeyboard](https://github.com/senzhk/ADBKeyBoard) 输入法（已内置 APK），
发送后自动还原原输入法。部分国产 ROM 的「安全守护」会拦截安装确认，需在手机上人工点一次。

## 真机验证记录

- vivo V2005A（Android 13）：投屏 / 群控 / 单独控制 / 中文输入 / 应用管理 / 直播链接 B站深链 全部通过
- vivo V2055A：快手 `/u/<用户名>` 链接深链直达（解析直播流 ID → `kwai://live/play/`）通过
- 已知限制：adb 偶发掉线需 `adb kill-server` 后「刷新 ADB」；手机熄屏时编码器可能输出雪花噪点（非故障）

## 技术要点

- scrcpy 3.3.1 协议：push server → adb forward localabstract → 设备名 + codec meta → PTS 帧
- WinUI 3 + Win2D：`MediaPlayer` 帧服务器模式（`IsVideoFrameServerEnabled` + `CopyFrameToVideoSurface`）→ `CanvasRenderTarget` GPU 直绘
- MSS 时间戳陷阱：scrcpy PTS 为设备开机微秒，需用合成时间戳喂 MediaStreamSource
- 同一设备同时只支持一路 scrcpy 会话（server 3.3.1 不支持自定义 socket 名）→ 单独控制窗口使用「会话转移」方案

## License

自定义许可协议（见 [LICENSE](LICENSE)）：

1. 你只需去做任何你想做的事，前提是禁止违反中国法律。
2. 商用需联系我议价（3546818701@qq.com）。

内含 scrcpy-server（Apache-2.0）、adb（Apache-2.0）、ADBKeyboard（MIT）。
