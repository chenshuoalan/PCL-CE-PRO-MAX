# PCL CE Pro Max

一个使用 WinUI 3 开发的 Minecraft Java 版启动器（界面风格仿 PCL CE），支持：

- 🎮 游戏下载与版本管理（Release / Snapshot，BMCLAPI 国内镜像加速）
- 🔌 Mod 加载器安装：Forge / Fabric / Legacy Fabric / NeoForge / OptiFine
- 📦 Modrinth 资源浏览与下载（Mod / 光影 / 材质包 / 数据包，官方图标）
  - 资源条目带「预览」「安装」「收藏」：预览页展示项目介绍与支持版本；安装时弹出窗口选择匹配的游戏版本与文件
  - 本体版本列表中选中版本后显示加载器选项（原版 / Fabric / Forge / NeoForge / OptiFine / Legacy Fabric）与「开始下载」
- 🌐 整合包下载与版本继承解析（inheritsFrom）
- 👤 多账号体系：离线账号、微软正版登录（OAuth 设备码流）、第三方 Yggdrasil（authlib-injector）
  - 启动页对齐官方 PCL CE：头像 + 「登录 / 切换账号」按钮 + 「购买正版 / 前往官网」入口；点「登录」自动发起微软设备码登录并弹出**内嵌 WebView2 登录小窗口**（无需跳出浏览器，可回退到浏览器）
- 🎨 应用图标使用 GitHub 上的 PCL CE 官方正版图标（小图标 + 多尺寸 ico）
- ⚙️ 游戏内存 / Java 路径 / 分辨率 / JVM 参数等实例设置
- 🌐 局域网联机助手：生成房间码 / 加入房间，直接写入游戏服务器列表（servers.dat）
  - **一键开局域网服务器**：自动下载对应版本的官方 server.jar，生成 eula.txt 与 server.properties，启动服务端并实时显示日志；开服后自动生成房间码并把本机地址写入服务器列表，支持停止/重启与打开服务端目录
- 🧰 百宝箱（日志查看等）
- 🚀 游戏启动（自动解析版本依赖、自动下载缺失库、Java 自动管理）

## 目录结构

```
PceCeProMax/
├── PceCeProMax.csproj      # 项目文件（WinUI 3 / .NET 8）
├── app.manifest            # 应用清单
├── App.xaml / App.xaml.cs  # 应用入口与全局异常处理
├── MainWindow.xaml(.cs)    # 主窗口（PCL 风格三段式布局）
├── Program.cs              # 自定义 Main（DISABLE_XAML_GENERATED_MAIN）
├── Pages/                  # 各功能页面
│   ├── LaunchPage          # 启动页（版本选择 / 启动）
│   ├── DownloadPage        # 下载页（版本 / Mod / 光影 / 整合包）
│   ├── AccountPage         # 账号页（离线 / 微软 / 第三方）
│   ├── InstanceSelectPage  # 版本选择
│   ├── InstanceSettingsPage# 实例设置
│   ├── SettingsPage        # 全局设置
│   ├── ToolsPage           # 百宝箱
│   ├── MultiplayerPage     # 联机助手（一键开服 / 房间码 / 服务器列表）
│   ├── MicrosoftLoginWindow# 内嵌 WebView2 微软登录小窗口
│   └── ResourceDetailPage  # 资源预览页（介绍 / 支持版本 / 安装）
└── Core/                   # 核心逻辑
    ├── LauncherCore.cs     # 启动器核心（下载 / 启动 / 版本解析）
    ├── AuthService.cs      # 账号认证（MSA / Yggdrasil / 离线）
    ├── MultiplayerService.cs # 联机：房间码 / servers.dat 读写
    ├── LanServerService.cs  # 一键开服：server.jar 下载 / 进程管理 / 日志
    ├── ResourceInstaller.cs # 资源安装：匹配版本弹窗 / 下载
    ├── AppSettings.cs      # 配置持久化
    └── AppData.cs          # 日志
```

## 构建与发布

依赖：Windows 10 1809+ / .NET 8 SDK / Windows App SDK 2.7

```bash
# 调试运行
dotnet build

# 发布为文件夹（推荐，稳定可靠）
dotnet publish -c Release -r win-x64 --self-contained -o publish

# 发布为单文件（注意：WinAppSDK 单文件模式存在上游缺陷，
# 部分环境会于 XAML 初始化时报 0x80040111，建议使用发布目录或自解压壳方案）
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

## 自解压壳（成品单 exe 方案）

仓库外部的 `PclLauncher` 项目（或见 Releases 的成品 exe）将发布目录打包为内嵌资源，
双击单 exe 后自动释放到同目录的 `PCL CE Pro Max\` 文件夹（`.minecraft` 也生成于此），
并自动启动主程序，实现"一个 exe 双击即用"的交付体验。

## 账号说明

- **微软正版**：OAuth 设备码流程，点「登录」后弹出内嵌 WebView2 登录小窗口（显示 microsoft.com/link 页面与验证码），输入代码即可登录，凭据自动刷新；窗口内也可选择「在浏览器中打开」。
  - 默认使用已获 Mojang 白名单的公共 client_id，因此微软授权页会显示 **Prism Launcher**。授权页的应用名称由微软服务器端的应用注册决定，**本地代码无法改写**。
  - 若要让授权页显示 **PCL CE Pro Max**：到 https://entra.microsoft.com 注册名为 `PCL CE Pro Max` 的应用（账户类型选「个人 Microsoft 账户」，身份验证勾选「允许公共客户端流」），再到 https://aka.ms/mce-reviewappid 提交 AppID 审核，通过后把 Client ID 填入账号页的「微软 Client ID」并保存；也可设置环境变量 `PCL_MS_CLIENT_ID`（优先级更高）。新 client_id 未通过 Mojang 审核时，登录最后一步会返回 403。
- **第三方**：输入 Yggdrasil 服务器地址 + 账号密码，自动注入 authlib-injector。
- **离线**：离线 UUID 按 MD5 生成（与主流启动器一致）。

## 许可

仅供学习交流使用。Minecraft 是 Mojang/Microsoft 的商标，本启动器与其无隶属关系。
