# Starward 定制版（桌面端 + 手机端）

一个基于 [Starward](https://github.com/Scighost/Starward) 的个人定制启动器，包含 **Windows 桌面端** 与 **Android 手机端** 两部分，支持两端抽卡记录端到端加密同步、扫码配对与长期重连。

> 本项目为个人学习与自用改版，非官方软件，与米哈游、鹰角网络及 Starward 原作者团队无隶属关系。游戏名称、图标与商标归各自权利人所有。

## 致谢与来源

| 项目 | 作者 | 说明 |
| --- | --- | --- |
| [Starward（米游启动器）](https://github.com/Scighost/Starward) | **Scighost** | 本项目的上游原版，MIT 协议 |
| [NagiYume/Starward](https://github.com/NagiYume/Starward) | **B 站 UP 主「渚汐奏梦」** | 本定制版桌面端的改版源码基础，感谢其公开的定制实现 |
| 本仓库 | 个人定制 | 在以上两者基础上继续修改，并新增 Android 手机端 |

原版与改版源码的 MIT 许可声明见 [LICENSE](LICENSE)，原作者版权均已保留。

## 功能亮点

### 桌面端（`desktop/`）
- 多游戏启动与状态管理：原神、崩坏：星穹铁道、绝区零、明日方舟：终末地
- 抽卡记录统计、卡池顺序调整（武器池优先）、后台增量更新与错误修复
- 官方公告窗口、启动器图标与托盘行为定制
- 自定义启动界面背景、静态/动态背景取色与背景速度调节
- 链接有效期估算与服务端校准、账号分栏与隐藏卡池
- 与手机端加密同步（扫码配对、房间码、长期重连）

### 手机端（`mobile/`）
- WinUI 3 风格响应式界面，底部单排四游戏 + 设置
- 背景延伸状态栏与手势条，支持相册自定义背景并记忆上次退出界面
- 应用内公告弹窗（加载官方公告页，不跳外部浏览器）
- 读取应用列表检测游戏安装状态：已安装一键跳转，未安装询问是否前往官网
- 抽卡记录更新与统计、倒计时显示、终末地本机登录与增量同步
- 与桌面端加密同步：AES-256-GCM / PBKDF2 端到端加密，36 张数据表哈希比对

## 目录结构

```
.
├── desktop/                 # Windows 桌面端源码（基于 Starward 0.19.6-1 定制）
│   └── src/Starward/        # 主程序（WinUI 3 / C# / XAML）
└── mobile/                  # Android 手机端 Gradle 工程
    ├── app/src/main/        # Java + WebView 前端（assets/）
    └── build-apk.sh         # 示例构建脚本
```

## 构建说明

### 桌面端
- 环境：Visual Studio 2022、.NET 9 SDK、Windows App SDK（WinUI 3）
- 用 Visual Studio 打开 `desktop/Starward.slnx`，选择 `x64` / `Release` 编译即可

### 手机端
- 环境：JDK 17、Android SDK（compileSdk 35）、Gradle 8.9
- 在 `mobile/` 目录执行 `gradle assembleRelease --no-daemon` 生成未签名 APK
- 使用自己的 keystore 签名后再安装（仓库不包含任何签名密钥）

### 同步服务器配置
两端加密同步需要一个自建的中转服务，默认地址已在源码中清空：
- 手机端：`mobile/app/src/main/assets/config.json` 中的 `serverUrl`
- 桌面端：`desktop/src/Starward/Features/Setting/MobileSyncService.cs` 中的 `DefaultServerUrl`

填入你自己部署的中转地址后，用桌面端生成配对码，手机端扫码即可连接。同步数据端到端加密，服务器只负责转发密文。

## 许可

本项目沿用上游 Starward 的 [MIT License](LICENSE)。使用、修改与再分发时请保留 Scighost 及本项目的版权与致谢声明。
