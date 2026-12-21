# AstraPrompt

**在 Windows 版 Codex 输入框旁，一键优化提示词。**

按平时的说法写下需求，点击 **优化**，就能对照原稿修改建议稿。点击 **采用** 将你编辑后的文字填回原输入框，**不会自动发送**。

[下载 Windows x64 版](https://github.com/smilestarss/AstraPrompt/releases/latest/download/AstraPrompt-windows-x64.zip) · [首次运行](#首次运行) · [更新记录](https://github.com/smilestarss/AstraPrompt/releases) · [反馈问题](https://github.com/smilestarss/AstraPrompt/issues)

<img src="menu-preview.png" alt="AstraPrompt 的优化菜单，含模型、推理强度和八种优化模式" width="224" align="right">

## 从草稿到提示词

以「编程开发」模式为例，改写时可以把任务目标和操作范围分开写清楚。

**原稿**

> 点保存有时没反应，帮我看看怎么复现，先别改代码。

**改写示例**

> 请排查点击「保存」偶尔无响应的问题。先列出复现步骤，再说明可能的原因。暂时只分析，不修改代码。

## 使用方法

1. 在 Codex 输入框写下草稿，点击 **优化**，或按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>P</kbd>。
2. 在预览窗口中直接编辑优化稿。勾选 **对照原稿** 可以并排查看修改前后的内容。
3. 点击 **采用** 回填，或点击 **复制**。刚回填的内容如果还没改动，可以从菜单选择 **恢复上次原稿**。

点击 **优化** 右侧的箭头，或右键点击按钮，即可切换模型、推理强度和优化模式。点击菜单外的空白处即可收起。

<br clear="right">

### 优化长文

长文出现滚动条后，可以停留在任意段落点击 **优化**。程序会读取整个输入框里的文字。勾选 **对照原稿** 可以核对首尾和段落。优化稿以纯文本回填，标题字号、加粗等富文本样式可能改变。

如果工具栏没有足够空间放置按钮，先点一下目标输入框，再按 **Ctrl + Alt + P**。如果这个组合被其他程序占用，AstraPrompt 会尝试注册 **Ctrl + Alt + Shift + P**。将鼠标悬停在「优化」按钮上可查看当前快捷键。

草稿、编辑偏好、模式说明和参考内容合计最多 100,000 个 UTF-16 代码单元。超出时程序会提示缩短内容，不会自行截断。模型实际可处理和生成的长度还取决于所选模型。

### 什么时候需要上下文

默认只使用当前草稿和你的编辑偏好。草稿里的「上一个方案」「刚才的报错」需要补充背景时，选择 **带上下文优化**。你可以粘贴参考材料，也可以点击 **读取近期对话** 或 **读取项目规则**。检查并删去无关内容，再点击 **开始优化**。

### 八种优化模式

| 想做什么 | 可选模式 |
| --- | --- |
| 日常提问、压缩重复表达、梳理复杂需求 | 智能优化、精简表达、深度优化 |
| 排查代码问题、描述仿真条件 | 编程开发、科研仿真 |
| 阅读论文、润色学术表达 | 文献阅读、学术写作 |
| 使用自己的改写规则 | 自定义 |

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

## 更新与回填问题

从系统托盘退出旧版，解压最新版本，再运行新版 `AstraPrompt.exe`。个人偏好保存在程序目录之外。如果你改过 `editor.md`，请保留自己的编辑规则。

**v0.1.3 修复长文滚动时「优化」按钮消失的问题。** 程序会跨过滚动容器定位底部工具栏，并在大段文字回填时等待读回的内容稳定。详见[优化长文](#优化长文)。

- **剪贴板里有截图或文件**　可以直接点 **采用**，不用先清空剪贴板。程序会保留这些内容，尝试直接写入原输入框。
- **提示「输入框不支持直接写入」**　部分输入框无法直接写入多行或较长的草稿。若剪贴板里的内容还需要保留，请先另行保存，再点 **复制** 并手动粘贴。
- **提示「原草稿已变化」**　程序会停止回填并保留编辑稿。点击 **复制**，回到原聊天对照当前内容后再决定如何合并。
- **无法核对原输入框**　切回原聊天，点一下输入框，再回到预览窗口点击 **采用**。如果仍未成功，可以复制编辑稿手动粘贴。

## 数据与限制

- 优化时通过本机 `codex exec` 把草稿、编辑偏好和本次选中的参考内容交给模型处理，会使用登录账号的模型额度。智能模式下，部分简短确认语可以在本地直接保留。
- 模型和偏好保存在 `%LOCALAPPDATA%\AstraPrompt\preferences.xml`。关闭上下文选项会清空本次参考内容。
- 点击 **采用** 时，程序会核对原输入框、原稿和选区。剪贴板中只有可备份的普通文本时，程序会临时使用剪贴板，并在内容未被其他程序改动时尝试恢复。手动点击 **复制** 会用优化稿替换剪贴板内容。
- 仅在菜单展开时检测菜单外的鼠标点击。关闭菜单后停止检测。通过系统托盘菜单可以退出程序。
- 输入框定位依赖 Codex 窗口结构和中文或英文控件名称。桌面端更新、窗口过窄或多个输入框同时可见时，按钮可能不显示。请先聚焦目标输入框并尝试加宽窗口。

## 从源码构建

在 Windows 上打开 PowerShell，进入仓库根目录，先退出已运行的 AstraPrompt，再执行以下命令。

```powershell
.\build.ps1
.\AstraPrompt.exe
```

构建脚本使用 .NET Framework 自带的 64 位 C# 编译器和 Windows UI Automation 程序集。编辑规则位于 [editor.md](editor.md)。
