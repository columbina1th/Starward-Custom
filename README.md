> 本仓库所有介绍由 WorkBuddy 编写。

# Starward

[![License: MITNC-1.0](https://img.shields.io/badge/License-MITNC--1.0-000000?style=flat-square)](LICENSE)

Windows 桌面端和 Android 手机端的启动器。原版是 [Scighost 的 Starward](https://github.com/Scighost/Starward)，这边基于 B 站 UP 主「渚汐奏梦」的 [Starward 改版](https://github.com/NagiYume/Starward)继续改。

桌面端能启动原神、崩铁、绝区零和终末地，改了背景取色、抽卡记录、公告窗口、图标和托盘这些地方。手机端主要看抽卡记录和公告，也能查游戏装没装、直接跳过去。两端可以扫码配对同步数据。

## 下载

[Release](../../releases) 里有打包好的成品：

- `Starward-v0.19.6-1-win-x64.zip`：桌面端，解压后运行根目录的 `Starward.exe`
- `StarwardCompanion.apk`：手机端，直接装

## 自己编译

桌面端用 VS 2022 + .NET 9 SDK + Windows App SDK，打开 `desktop/Starward.slnx`，选 x64 / Release。

手机端用 JDK 17 + Android SDK 35，在 `mobile/` 里跑 `gradle assembleRelease --no-daemon`，出来是未签名包，用自己的 keystore 签一下。

## 同步地址

源码里默认地址留空了，自己搭好中转服务后填这两个地方：

- 手机端：`mobile/app/src/main/assets/config.json` 里的 `serverUrl`
- 桌面端：`desktop/src/Starward/Features/Setting/MobileSyncService.cs` 里的 `DefaultServerUrl`

填好之后在桌面端生成配对码，手机端扫码连上就行。

## 许可

自己改的部分用 [MITNC-1.0](LICENSE)，上游 Starward 和渚汐奏梦改版的代码仍旧用 [MIT](LICENSE-UPSTREAM)。
