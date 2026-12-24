# Surface Jukebox 独立点歌台（Fork）

本仓库是 [114514Pro-dev/SurfaceJukebox](https://github.com/114514Pro-dev/SurfaceJukebox) 的 Fork。

## 修改内容

- **移除了原仓库中默认注册的六处固定点歌台**
- **将原有的 `Add()` 方法调整为两个重载：**
  - Local坐标注册：使用房间Local坐标和 `RoomName` enum指定位置。
  - 世界坐标注册：直接使用世界坐标指定位置。
- **移除了点歌台状态的 JSON 持久化:** 点歌台状态仅在插件生命周期内保存。
- **调整了点歌台加载流程:** 在回合开始时统一加载点歌台。

## 如何使用 Add() 注册点歌台（个人思路，仅供参考）

1. 获取目标房间的 `Transform`。
2. 使用 `roomTransform.InverseTransformPoint(worldPosition)` 将世界坐标转换为房间Local坐标。
3. 调用 `Add()` 方法，传入对应的Local坐标和 `RoomName` enum。
4. 完成注册。

## 介绍

对准面板按 E 操作。每台点歌台拥有独立的播放源、播放进度、音量和循环模式。

原版插件作者：星河梦影开发团队。

## 安装与升级

1. 在服务器安装 FFmpeg。插件会通过 PATH 调用它，也可以通过配置文件中的 `FfmpegPath` 指定 FFmpeg 可执行文件路径。
2. 将 `SurfaceJukebox.dll` 放入 `LabAPI/plugins/<游戏端口>/`。
3. 将本地曲目放入 `LabAPI/configs/<游戏端口>/Surface Jukebox/tower-music`，子目录会作为歌单。也可以在 `library_folders` 中填写现有曲库的绝对路径。从服务器控制台或持有 Broadcasting 权限的 RA 运行 `jukeboxrescan`，即可刷新所有已注册点歌台共用的本地曲库。
4. 本地歌词使用 UTF-8 编码的同名 `.lrc` 文件，放在音频文件旁。双语歌词的原词与译文可以使用相同时间戳。`lyrics` 配置控制悬浮歌词的颜色和上下文。

`adminTower` 默认为 `false`；需要时可显式设为 `true`。其专用布局及收听范围可在配置中调整。

## 网易云点歌

游戏服务器上运行随包提供的 netease-qr 后台。后端依赖 Node.js 22 或更新版本。配置同机通信密钥，启动后台后用网易云 App 扫码，勾选允许点播的歌单并点击「保存选择」。若服务器已运行相同版本的扫码后台，独立版可使用同一后台和密钥，沿用其登录会话和歌单选择。新服务器需要管理员单独授权。详细步骤见 [扫码登录与后台配置](netease-qr/README.md)。

在任意点歌台按「换播放源」切到「网易云」，再用「换歌单」挑选已开放的歌单，对准曲目按 E 播放。后台点击「刷新歌单」后，点歌台会在下次同步时重读列表。可继续访问的当前歌曲保持进度，移出歌单的当前歌曲停止。网易云提供定时歌词时，白板或悬浮歌词区同步显示原词及可用译文。

## 从源码构建

**当前适配版本**
- SL: `15.0.0-PUBLIC-BETA-2-78F82A89`
- Labapi: `2.0.0`

请自行配置项目所需的依赖 DLL，完成配置后使用 Visual Studio 或 .NET CLI 编译。

## 开源许可

本项目按 GNU GPL 第 3 版（GPL-3.0-only）发布。分发本插件的修改版时，请按协议提供相应源码并保留许可声明。详见 [许可证全文](LICENSE)。
