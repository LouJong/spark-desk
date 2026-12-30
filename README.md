# 火花助手 · SparkDesk

一款用 C#、WPF 和 WebView2 编写的 Windows 桌面应用。在同一个窗口查看抖音聊天火花的天数和重燃状态、预览续火花对象，并管理发送文案。

![火花助手设置页，展示四种主题和液态玻璃开关](docs/settings.png)

## 首次使用

1. 打开应用，点击「登录抖音账号」，在内嵌的抖音官方页面完成扫码和确认。
2. 在「火花状态」中查看最近同步的会话。同步失败时会保留上次成功的快照。
3. 在「自动续火花设置」中检查预览范围和文案。默认关闭自动发送，也可以单独确认手动发送。
4. 在「设置」中选择橙色、浅色、深色或跟随系统，按需启用液态玻璃效果。

> [!IMPORTANT]
> 开启自动续火花后，程序会在启动时向符合条件的好友发送真实消息。范围会随当前有火花的会话变化。启用前请检查文案，并确保对方愿意收到消息。请遵守平台规则。

## 从源码运行

使用 Windows 10/11 x64、[.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) 和 [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。在项目根目录打开 PowerShell，执行以下命令。

```powershell
dotnet restore .\SparkDesk.csproj --configfile .\NuGet.Config
dotnet build .\SparkDesk.csproj -c Release --no-restore
.\bin\Release\net9.0-windows\SparkDesk.exe
```

开发时可为每次测试指定空白目录，隔离日常使用的登录会话和发送设置。

```powershell
$profileDir = Join-Path $env:TEMP ("SparkDesk-Test-" + [guid]::NewGuid())
.\bin\Release\net9.0-windows\SparkDesk.exe --data-dir $profileDir
```

## 版本管理

查看[更新记录](CHANGELOG.md)和[历史版本](https://github.com/LouJong/spark-desk/tags)。每个正式版本对应一个带注释的 Git 标签，例如 `v0.3.0`。界面和安装包的版本号都来自[项目配置](SparkDesk.csproj)中的 `Version`。

| 升级类型 | 用途 | 从 0.3.0 升级的示例 |
| --- | --- | --- |
| `patch` | 修复问题 | 0.3.1 |
| `minor` | 增加兼容功能 | 0.4.0 |
| `major` | 不兼容变更或进入首个稳定版 | 1.0.0 |

维护者先在[更新记录](CHANGELOG.md)的「未发布」下填写变更，和代码一起提交到 `main`，同步远端分支和标签后运行[版本脚本](packaging/New-Version.ps1)。

```powershell
# 预览下一版本，不改文件
.\packaging\New-Version.ps1 -Bump patch -WhatIf
# 更新项目和变更记录，构建验证后在本地提交并打标签
.\packaging\New-Version.ps1 -Bump patch
```

脚本不会自动推送。检查构建结果后，执行脚本输出的推送命令，将分支和本次标签一起提交到 GitHub。已发布标签保留原指向，修正问题时创建新版本。

可用 `git worktree add --detach ..\spark-desk-v0.3.0 v0.3.0` 在独立目录查看旧版源码。需要分发 Windows 安装包时，使用对应标签的干净源码运行下方打包命令。

## 制作安装包

在 PowerShell 中运行[打包脚本](packaging/Build-Installer.ps1)。

```powershell
.\packaging\Build-Installer.ps1
```

- 脚本从 NuGet 获取运行库，下载并校验 Inno Setup 和 WebView2 引导程序。可用 `-IsccPath` 指定已安装的 Inno Setup 7 编译器。
- 安装包默认输出到当前用户「下载」中的「火花助手」文件夹。可用 `-OutputDirectory` 自定义输出目录。
- 安装包自带 .NET 桌面运行时。缺少 WebView2 时需要联网补装。程序仅为当前用户安装，默认创建桌面和开始菜单快捷方式，安装结束后不会自动启动。
- 若要更新已安装的程序，先关闭应用，再运行新安装包。默认构建未附加代码签名。

## 同步和数据保留

| 项目 | 行为 |
| --- | --- |
| 登录 | 使用应用专属 WebView2 配置，与日常浏览器分开。登录页面由抖音提供。 |
| 同步 | 启动时拉取一次快照，自动发送完成后复核一次。关闭应用后不会后台运行。 |
| 去重 | 按本机日期和会话记录发送结果。发送结果不明确时，当天不自动重发。 |
| 存储 | 当前用户的本地应用数据目录保存会话、快照、头像、策略和发送记录。外观偏好单独保存。 |
| 退出和卸载 | 卸载保留个人数据。共用电脑上请先在应用内退出登录，清除本地登录会话。 |

项目与抖音官方无隶属关系。消息页面或数据格式变更可能导致同步、解析或发送失败。反馈问题时请勿上传登录二维码、Cookie、聊天记录、好友标识或完整的用户数据目录。

## 代码导览

| 模块 | 入口 |
| --- | --- |
| 窗口和启动流程 | [MainWindow.xaml.cs](MainWindow.xaml.cs) |
| 登录与状态读取 | [DouyinBrowserSession.cs](Services/DouyinBrowserSession.cs) 和 [SparkProtobufParser.cs](Services/SparkProtobufParser.cs) |
| 发送及去重 | [AutoCare.cs](Services/AutoCare.cs) 和 [DouyinSendSession.cs](Services/DouyinSendSession.cs) |
| 外观与界面 | [主题资源](Themes) 和 [视图](Views) |
| Windows 安装向导 | [SparkDesk.iss](packaging/SparkDesk.iss) |

## 许可证

源码采用 [MIT 许可证](LICENSE)。第三方组件遵循各自的许可条款。
