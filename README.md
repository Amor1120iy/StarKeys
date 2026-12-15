# 星奏 · StarKeys

《星布谷地》Windows 演奏助手。拖入音乐，自动生成竖笛旋律和尤克里里和弦，可双声部试听、导出 MP3，或用游戏里的当前乐器演奏。

内置《团子大家族》和《小星星》。升级会保留自己导入的曲谱。

**[下载 Windows x64 版](https://github.com/Amor1120iy/StarKeys/releases/latest)**　·　[更新日志](CHANGELOG.md)　·　[权限与数据](#权限与数据)

![星奏 v1.8.0 主界面，展示《团子大家族》的竖笛旋律谱和七键预览](docs/images/starkeys-v1.8.0.png)

## v1.8.0 更新

- **曲谱预览** 按列对齐时间、音符和按键。缩放窗口时，预览区自动调整每屏行数，避免最后一行只显示一半。
- **演奏设置** 将「双声部合奏」「导入时自动规整」「竖笛快段连音」改为滑动开关。下拉菜单用蓝色对勾标记当前选项。
- **曲库与日志** 增加曲目总数，鼠标悬停可查看完整曲名。滚动条更细，日志时间与内容分列显示。

## 运行环境

- 64 位 Windows，安装 [.NET 8 桌面运行时（Windows x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。音频导入和导出依赖 Windows 媒体组件（Media Foundation）。
- 游戏内演奏需要《星布谷地》PC 客户端。单独识谱和试听无需启动游戏。

## 快速开始

1. 下载 [Windows 版压缩包](https://github.com/Amor1120iy/StarKeys/releases/latest)，解压后双击 `StarKeys.exe`。升级前请退出旧版，避免占用快捷键。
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
