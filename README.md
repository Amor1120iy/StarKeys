# 星奏 · StarKeys

《星布谷地》Windows 演奏助手。拖入音乐，自动生成竖笛旋律和尤克里里和弦，可双声部试听、导出 MP3，或用游戏里的当前乐器演奏。

默认内置《团子大家族》和《小星星》。升级会保留自己导入的曲谱。

## 运行环境

- 64 位 Windows，安装 [.NET 8 桌面运行时（Windows x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。音频导入和导出依赖 Windows 媒体组件（Media Foundation）。
- 游戏内演奏需要《星布谷地》PC 客户端。单独识谱和试听无需启动游戏。

## 快速开始

1. 从 [Releases](https://github.com/Amor1120iy/StarKeys/releases/latest) 下载 Windows 压缩包，解压后普通双击 `StarKeys.exe`。
2. 拖入 MP3、FLAC 或 WAV 等音频，选中曲谱后点击「试听」。复杂伴奏可能影响识谱准确度。
3. 打开游戏七键乐器界面，保持 `A S D F J K L` 完整可见。点击「游戏试音」，按 **F9** 开始，按 **F10** 停止。

## 权限与数据

| 功能 | 使用范围 |
| --- | --- |
| 导入与保存 | 读取所选文件，在 `%LOCALAPPDATA%\StarKeys` 保存曲谱和日志，导出到指定位置。 |
| 乐器识别 | 查找游戏窗口，试音和演奏时截取前台游戏窗口底部的音键区域，识别当前乐器。 |
| 键盘控制 | 注册 F9、F10 全局快捷键，向前台游戏模拟七键输入。切离游戏会停止演奏。 |
| 管理员权限 | 主窗口使用普通权限。仅当游戏以管理员身份运行时，试音和演奏才会请求单独授权演奏组件。 |

音频和画面在本机处理。请仅在游戏规则允许的场景使用。

## 从源码运行

安装 .NET 8 SDK 后，在项目目录执行 `dotnet run --project StarKeys.csproj -c Release`。构建时自动还原 [NAudio](NAudio-LICENSE.txt) 依赖。

界面交互参考 [MaaPetit](https://github.com/architect9331/MaaPetit)。
