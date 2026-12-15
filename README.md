# AstraPrompt

在 Windows 版 Codex 的输入框旁，把草稿改成更清楚的提示词。先预览和编辑，点 **采用** 才会回填，发送由你决定。

[下载 Windows x64 版](https://github.com/smilestarss/AstraPrompt/releases/latest/download/AstraPrompt-windows-x64.zip) · [查看版本记录](https://github.com/smilestarss/AstraPrompt/releases) · [反馈问题](https://github.com/smilestarss/AstraPrompt/issues)

<img src="menu-preview.png" alt="AstraPrompt 的优化菜单，含模型、推理强度和八种优化模式" width="224" align="right">

## 日常使用

1. 在 Codex 输入框写下草稿，点击 **优化** 或按 **Ctrl + Alt + P**。
2. 在预览窗口中编辑结果，也可以勾选 **对照原稿**。
3. 点击 **采用** 回填输入框，或者点击 **复制**。需要恢复时，从菜单选择 **恢复上次原稿**。

点击按钮右侧的箭头或右键打开菜单。可以切换模型、推理强度和优化模式，点菜单外的空白处即可收起。

**按需加入上下文**　默认只处理草稿和已设置的编辑偏好。选择 **带上下文优化** 后，可手动粘贴参考材料，或点击按钮读取近期对话、项目规则。检查内容后再开始优化。

**八种模式**　智能优化、精简表达、深度优化、编程开发、科研仿真、文献阅读、学术写作、自定义。

<br clear="right">

## 首次运行

需要 Windows x64、.NET Framework 4.8、Codex 桌面端和可用的 Codex CLI。AstraPrompt 是独立运行的第三方 WinForms 工具，通过 Windows UI Automation 定位输入框。

1. 下载并解压 Windows 版压缩包，将 `AstraPrompt.exe` 和 `editor.md` 保存在同一目录。
2. 为优化器的独立 Codex 目录配置登录。已配置的用户可以跳过这一步。首次使用可在能运行 `codex` 的 PowerShell 中执行以下命令，按 CLI 提示登录。
3. 双击 `AstraPrompt.exe`，切回 Codex 聊天窗口。在 **偏好设置** 中选择你的账号可用的模型。菜单中的示例模型以实际可用权限为准。

```powershell
$originalHome = $env:CODEX_HOME
$base = if ($originalHome) { $originalHome } else { Join-Path $HOME '.codex' }
try {
    $env:CODEX_HOME = Join-Path $base 'astra-prompt'
    New-Item -ItemType Directory -Force -Path $env:CODEX_HOME | Out-Null
    if (-not (Test-Path -LiteralPath (Join-Path $env:CODEX_HOME 'auth.json'))) {
        codex login
    }
    codex login status
} finally {
    $env:CODEX_HOME = $originalHome
}
```

当前版本要求独立目录中存在 `auth.json`。如果 CLI 仅使用系统凭据库，可能无法通过这一检查。不要将登录文件放进程序目录或提交到 GitHub。

## 数据与限制

- 优化时通过本机 `codex exec` 把草稿、编辑偏好和本次选中的参考内容交给模型处理，会使用登录账号的模型额度。智能模式下，部分简短确认语可以在本地直接保留。
- 模型和偏好保存在 `%LOCALAPPDATA%\AstraPrompt\preferences.xml`。关闭上下文选项会清空本次参考内容。
- 回填会临时使用剪贴板，并在剪贴板未被其他程序改动时尝试恢复。若草稿已变化、含嵌入对象或焦点发生变化，请使用 **复制** 并手动检查。
- 仅在菜单展开时检测菜单外的鼠标点击。关闭菜单后停止检测。通过系统托盘菜单可以退出程序。
- 输入框定位依赖 Codex 窗口结构和中文或英文控件名称。桌面端更新、窗口过窄或多个输入框同时可见时，按钮可能不显示。请先聚焦目标输入框并尝试加宽窗口。

## 从源码构建

在 Windows 上打开 PowerShell，进入仓库根目录，先退出已运行的 AstraPrompt，再执行以下命令。

```powershell
.\build.ps1
.\AstraPrompt.exe
```

构建脚本使用 .NET Framework 自带的 64 位 C# 编译器和 Windows UI Automation 程序集。编辑规则位于 [editor.md](editor.md)。
