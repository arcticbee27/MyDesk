# MyDesk

MyDesk 是一款专为上课记笔记与整理课程资料打造的本地 Windows 桌面应用（基于 .NET 10 / WPF），支持分科目管理、三种 Markdown 编辑模式、LaTeX 公式、代码高亮、手绘草图、PDF / Office 文档预览与文字提取、分屏对照与全文搜索。

> **本项目代码完全由AI生成，经过人工用例测试与提出修改意见。**

本项目持续维护与完善，如果你有任何建议、发现bug，或者有更好的想法，欢迎提Issue。

## 主要特性

### 科目与资料管理

- **层级整理**：按科目建立多级文件夹，支持「最近删除」（保留 30 天，支持恢复或彻底删除）。

![](docs/1.png)

- **多格式导入与预览**：支持导入与管理 `.md`、`.txt`、`.pdf`、`.ppt`、`.pptx`、`.doc`、`.docx`；支持批量多选、移动、导出与删除，导出 Markdown 时自动携带关联图片与草图。

![](docs/2.png)

- **文档按页提取文字**：支持 PDF（内置 PDFium）、PowerPoint 与 Word 文档的预加载及按页提取、复制文字（如 `1,3-5`）。

![](docs/3.png)

- **双窗格分屏**：左右独立浏览文档或笔记；两边打开同一份笔记时正文与保存状态实时同步。

![](docs/5.png)

### Markdown 编辑器

- **三种编辑模式**：

  - **即时渲染**：所见即所得，点击段落展开源码编辑。
  - **源码模式**：专注纯文本源码编写。
  - **双栏预览**：左侧编辑、右侧实时渲染，支持双向同步滚动。

![](docs/7.png)

- **丰富的排版与扩展语法**：

  - **LaTeX 数学公式**：行内公式 `$...$` 与独立公式 `$$...$$`，点击可复制源码。
  - **代码语法高亮**：支持 C/C++、C#、Python、Java、JS/TS、SQL、HTML/CSS、JSON/YAML、Bash、PowerShell、MATLAB、R 等，带行号与一键复制。
  - **表格编辑**：支持快捷插入表格、Tab 单元格跳转、右键增删行列/设置对齐，以及粘贴 Excel / TSV 自动转 Markdown 表格。
  - **扩展语法**：任务列表（预览可直接勾选）、高亮 `==文字==`、删除线 `~~文字~~`、上下标、脚注、`[TOC]` 自动目录、提示/警告/信息块（`:::note` / `:::warning` / `:::info`）。

![](docs/6.png)

- **高效导航与图片/草图**：

  - **标题大纲**与文档阅读位置记忆。
  - 支持本地图片插入、拖拽导入、剪贴板粘贴、预览区拖拽缩放与独立大图查看器。
  - 内置**手绘草图画板**，支持画笔、橡皮、基础图形、可编辑文本框与缩放。

### 搜索与外观

- **多范围搜索**：支持当前文件夹与全局搜索，以及编辑器内正文搜索、命中高亮与批量替换/删除，附带搜索历史管理。
- **主题外观**：支持白日模式、暗夜模式与跟随系统，支持在设置中自定义默认 Markdown 编辑模式。

## 快速开始

### 直接使用（推荐）

1. 前往 [Releases](https://github.com/arcticbee27/MyDesk/releases) 页面下载最新版 `MyDesk-vX.X.X-win-x64.zip`。
2. 解压后双击运行 `MyDesk.exe`（无需单独安装 .NET 运行时）。
3. 笔记默认保存在程序同级或上级目录的 `笔记` 文件夹中，纯本地存储。

> **提示：预览及提取 PowerPoint / Word 文字需要本机安装 Microsoft Office；PDF 预览与文字提取已内置PDFium。**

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

Markdown编辑器部分功能与实现参考[MarkText](https://github.com/marktext/marktext)。

## 版本记录

### V0.1.0

- 新增支持markdown与txt编辑的文本编辑器

### V0.1.1

- 修复 bug，增加绘图功能，优化显示

### V0.2.0

- 新增多级菜单，支持分科目存储笔记

### V0.2.1

- 新增右键菜单，修改 UI

### V0.2.2

- 新增批量选择，增加右键菜单功能，统一文字编辑器与资源管理器的返回逻辑

### V0.2.3

- 新增功能栏，集成回退、前进、新建等功能

### V0.2.4

- 修复 bug，优化文字描述

### V0.2.5

- 优化操作体验

### V0.2.6

- 支持导入、预览和导出 PDF、PowerPoint 与 Word 文件。

### V0.3.0

- 更新保存并查看PPT、PDF、WORD文件功能。

### V0.3.1

- 修复bug。

### V1.0.0

- 新增分屏功能。

### V1.0.1

- 调整页面布局。

### V1.0.2

- 将提取文字功能更新为预加载。

### V1.1.0

- 加入全局搜索功能。

### V1.1.1

- 加入局部搜索与文字编辑器内搜索功能。

### V1.1.2

- 修复bug。优化搜索逻辑。UI调整。文本修改。

### V1.1.3

- 优化分屏，新增全选勾选框，优化文本编辑器内搜索。

### V1.1.4

- 新增搜索记录。UI调整。

### V1.1.5

- 修复bug，UI优化。

### V1.2.0

- 增加暗夜模式，全新视觉风格设计。

### V1.3.0

- md编辑器体验优化。

### V1.3.1

- 新增标题大纲、同步滚动及位置记忆功能，优化编辑器工具栏与状态栏布局。

### V1.3.2

- 新增数学公式、代码语法高亮、Markdown 表格编辑及扩展语法支持。

### V1.3.3

- 新增即时渲染、源码模式与双栏预览三种编辑模式，优化 Markdown 解析、渲染和编辑性能。

### V1.3.4

- UI与bug修复。

### V1.3.5

- bug修复。

### V1.3.6

- bug修复。

### V1.3.7

- bug修复。

### V1.4.0

- 支持自定义存储位置，增加一键迁移功能。

### V1.5.0

- 增加课件笔记关联功能。

### V1.5.1

- 完善分屏逻辑，修复bug。

### V2.0.0

- 全新UI主题！

### V2.1.0

- 适配英文。
