# MyDesk

MyDesk 是一款专为上课记笔记与整理课程资料打造的本地 Windows 桌面应用（基于 .NET 10 / WPF），支持分科目管理、三种 Markdown 编辑模式、LaTeX 公式、代码高亮、手绘草图、PDF / Office 文档预览与文字提取、课件与笔记双向关联、双窗格分屏、全文搜索、多套主题外观、中英文界面与自定义本地存储迁移。

> **本项目代码完全由 AI 生成，经过人工用例测试与提出修改意见。**

本项目持续维护与完善，如果你有任何建议、发现 bug，或者有更好的想法，欢迎提 Issue。

## 主要特性

### 科目与资料管理

- **层级整理**：按科目建立多级文件夹，支持「最近删除」（保留 30 天，支持恢复或彻底删除）。

![科目管理首页](docs/01-subjects-home.png)

- **多格式导入与预览**：支持导入与管理 `.md`、`.txt`、`.pdf`、`.ppt`、`.pptx`、`.doc`、`.docx`；支持批量多选、剪切/复制粘贴、移动、导出与删除，导出 Markdown 时自动携带关联图片与草图。

![多格式资料管理](docs/02-course-files.png)

- **文档按页提取文字**：支持 PDF（内置 PDFium）、PowerPoint 与 Word 文档的预加载及按页提取、复制文字（支持单页与范围，如 `1,3-5`）。

![PDF 预览与按页提取文字](docs/03-pdf-extract-text.png)

- **课件与笔记双向关联**：在预览课件时可一键「引用此页」向笔记插入带页码的来源链接，也可在「关联笔记」侧边栏按页查看并一键定位到对应笔记段落；点击笔记中的来源链接即可自动分屏并跳转至对应课件与页码。

![课件与笔记双向关联](docs/04-courseware-linked-notes.png)

- **双窗格分屏**：左右窗格独立浏览课件或笔记，边看课件边做笔记；两边打开同一份笔记时正文与保存状态实时同步。

![双窗格分屏对照](docs/05-split-view.png)

### Markdown 编辑器

- **三种编辑模式**：
  - **即时渲染**（`Ctrl+Shift+1`）：所见即所得，点击段落即可展开源码编辑。
  - **源码模式**（`Ctrl+Shift+2`）：专注纯文本源码编写。
  - **双栏预览**（`Ctrl+Shift+3`）：左侧编辑、右侧实时渲染，支持双向同步滚动。

![Markdown 双栏预览](docs/06-markdown-split-preview.png)

- **丰富的排版与扩展语法**：
  - **LaTeX 数学公式**：行内公式 `$...$` 与独立公式 `$$...$$`，点击公式即可复制 LaTeX 源码。
  - **代码语法高亮**：支持 C/C++、C#、Python、Java、JS/TS、SQL、HTML/CSS、JSON/YAML、Bash、PowerShell、MATLAB、R 等，带行号与一键复制。
  - **表格编辑**：支持快捷插入表格、Tab 单元格跳转、右键增删行列/设置对齐，以及粘贴 Excel / TSV 自动转换为 Markdown 表格。
  - **扩展语法**：任务列表（预览可直接勾选）、高亮 `==文字==`、删除线 `~~文字~~`、上下标、脚注、`[TOC]` 自动目录、提示/警告/信息块（`:::note` / `:::warning` / `:::info`）。

- **高效导航与图片/草图**：
  - **标题大纲**（`Ctrl+Shift+O`）与文档阅读位置记忆。
  - 支持本地图片插入、拖拽导入、剪贴板粘贴、预览区拖拽缩放与独立大图查看器。
  - 内置**手绘草图画板**，支持画笔、橡皮、基础图形、可编辑文本框与缩放。

![Markdown 即时渲染与标题大纲](docs/07-markdown-instant-outline.png)

### 主题外观、多语言与本地存储

- **多范围搜索**：支持当前文件夹与全局搜索，以及编辑器内正文搜索、命中高亮与批量替换/删除，附带搜索历史管理。
- **全新主题外观**：支持白日模式、暗夜模式与跟随系统，内置 4 套风格主题（晴空钴蓝、冰川电青、暖纸翠墨、落日珊瑚）；可在设置中自定义默认 Markdown 编辑模式及课件/笔记关联跳转窗格方向。

![主题外观与偏好设置](docs/08-settings-themes.png)

- **中英文界面适配**：支持简体中文、English 与跟随系统语言自动切换。

![英文界面适配](docs/09-english-ui.png)

- **纯本地存储与一键迁移**：笔记默认保存于用户文档目录（`Documents\MyDesk`），所有数据纯本地存储；支持在设置中自定义存储位置、一键完整迁移整个笔记库（含图片、缓存、搜索记录与最近删除），并自动检测与引导迁入旧版 `笔记` 目录。

## 快速开始

### 直接使用（推荐）

1. 前往 [Releases](https://github.com/arcticbee27/MyDesk/releases) 页面下载最新版 `MyDesk-vX.X.X-win-x64.zip`。
2. 解压后双击运行 `MyDesk.exe`（无需单独安装 .NET 运行时）。
3. 笔记默认保存在用户文档目录下的 `MyDesk` 文件夹（可在「设置 → 笔记存储位置」中自由切换目录或一键迁移），纯本地存储。

> **提示：预览及提取 PowerPoint / Word 文字需要本机安装 Microsoft Office；PDF 预览与文字提取已内置 PDFium，开箱即用。**

### 从源码构建

环境要求：Windows 10 / 11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/download)。

```powershell
# 克隆仓库
git clone https://github.com/arcticbee27/MyDesk.git
cd MyDesk

# 编译运行
dotnet run

# 发布单文件自包含版本
dotnet publish MyDesk.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true
```

## 开源协议与第三方致谢

本项目基于 [MIT License](LICENSE) 开源。

使用到的第三方组件许可证详见 `Dependencies/Pdfium/licenses/` 与发布包中的 `licenses/` 目录：

- [Markdig](https://github.com/xoofx/markdig)（BSD-2-Clause）
- [PDFium](https://pdfium.googlesource.com/pdfium/)

Markdown 编辑器部分功能与实现参考 [MarkText](https://github.com/marktext/marktext)。

## 版本记录

### V2.1.1

- README.md更新。

### V2.1.0

- 适配英文界面，支持简体中文、English 与跟随系统切换。

### V2.0.0

- 全新 UI 视觉与主题系统，新增 4 套风格主题（晴空钴蓝、冰川电青、暖纸翠墨、落日珊瑚）。

<details>
<summary>展开查看更早版本记录（V0.1.0 – V1.5.1）</summary>

### V1.5.1

- 完善分屏逻辑，修复 bug。

### V1.5.0

- 增加课件笔记关联功能。

### V1.4.0

- 支持自定义存储位置，增加一键迁移功能。

### V1.3.7

- bug 修复。

### V1.3.6

- bug 修复。

### V1.3.5

- bug 修复。

### V1.3.4

- UI 与 bug 修复。

### V1.3.3

- 新增即时渲染、源码模式与双栏预览三种编辑模式，优化 Markdown 解析、渲染和编辑性能。

### V1.3.2

- 新增数学公式、代码语法高亮、Markdown 表格编辑及扩展语法支持。

### V1.3.1

- 新增标题大纲、同步滚动及位置记忆功能，优化编辑器工具栏与状态栏布局。

### V1.3.0

- Markdown 编辑器体验优化。

### V1.2.0

- 增加暗夜模式，全新视觉风格设计。

### V1.1.5

- 修复 bug，UI 优化。

### V1.1.4

- 新增搜索记录，UI 调整。

### V1.1.3

- 优化分屏，新增全选勾选框，优化文本编辑器内搜索。

### V1.1.2

- 修复 bug，优化搜索逻辑，UI 调整，文本修改。

### V1.1.1

- 加入局部搜索与文字编辑器内搜索功能。

### V1.1.0

- 加入全局搜索功能。

### V1.0.2

- 将提取文字功能更新为预加载。

### V1.0.1

- 调整页面布局。

### V1.0.0

- 新增分屏功能。

### V0.3.1

- 修复 bug。

### V0.3.0

- 更新保存并查看 PPT、PDF、Word 文件功能。

### V0.2.6

- 支持导入、预览和导出 PDF、PowerPoint 与 Word 文件。

### V0.2.5

- 优化操作体验。

### V0.2.4

- 修复 bug，优化文字描述。

### V0.2.3

- 新增功能栏，集成回退、前进、新建等功能。

### V0.2.2

- 新增批量选择，增加右键菜单功能，统一文字编辑器与资源管理器的返回逻辑。

### V0.2.1

- 新增右键菜单，修改 UI。

### V0.2.0

- 新增多级菜单，支持分科目存储笔记。

### V0.1.1

- 修复 bug，增加绘图功能，优化显示。

### V0.1.0

- 新增支持 Markdown 与 TXT 编辑的文本编辑器。

</details>
