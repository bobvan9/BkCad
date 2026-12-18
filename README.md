# BkCad

BkCad 是用 C#/.NET 重写的桌面 CAD 工作区，移植自基于浏览器的
[Puter "everything" `src/cad`](https://github.com/HeyPuter/everything/tree/main/src/cad)：
逐模块重写，尽量与原版保持一致——同样的命令、同样的提示、同样的几何结果、同样的边界情况。

CAD 内核（模型、几何、渲染、编辑引擎、文件格式）与平台无关；桌面外壳基于 WPF（`src/BkCad.App/Ui` 提供 WinForms 风格的控件层），画布用 SkiaSharp 渲染。

## 下载

Windows x64 安装包见 [Releases](https://github.com/bobvan9/BkCad/releases)：下载 `BkCad-<版本>-win-x64-setup.msi` 后双击运行安装（自带 .NET 运行时）。公司网络无法访问 GitHub 的电脑可改用镜像下载页 <https://app.bkerp.cn/bkcad/>（同一安装包，应用内更新检查也走该地址）。安装包按计算机（perMachine）安装，需要管理员权限：默认安装到 `C:\Program Files\BkCad`，安装向导中可以选择其他安装目录（例如 `D:\BkCad`），会在所有用户的“开始”菜单和桌面创建 BkCad 快捷方式；卸载可在 Windows“设置 → 应用”中完成。安装包只为 `.pdf`、`.dwg`/`.dxf`/`.cad` 以及 `.step`/`.stp`/`.igs`/`.iges`/`.sldprt`/`.x_t`/`.stl`/`.bk3d` 登记“打开方式”入口（各自的程序标识和文件图标），不会把这些类型设为默认打开程序：默认打开方式需在文件的“打开方式 → 选择其他应用”或“设置 → 默认应用”中手工选择 BkCad 并设为始终使用。在“打开方式”中选定 BkCad 后双击文件，或用 `BkCad.App.exe "<文件路径>"` 启动时会跳过选择器，直接进入对应工作区。安装新版本时会自动卸载已安装的旧版本，安装路径默认沿用上次选择的目录（例如 `D:\Program Files\BkCad`）。

PDF 工作区需要 Microsoft Edge WebView2 运行时（Windows 11 已自带）。

## 项目结构

| 项目 | 内容 |
| --- | --- |
| `src/BkCad.Core` | 图形模型：实体、表（图层、线型、文字/标注样式、图块）、单位、颜色、填充图案、撤销/重做事务 |
| `src/BkCad.Geometry` | 纯几何：求交、修剪/圆角/偏移/合并/打断、细分、文字排版、空间索引、对象捕捉 |
| `src/BkCad.Rendering` | 相机、画笔 / 显示项（与 SkiaSharp 无关的接缝层，供测试使用） |
| `src/BkCad.Editor` | 编辑引擎：命令注册表与完整命令集、夹点、拾取、捕捉、选择窗口、输入栈、预览 |
| `src/BkCad.Io` | 文件读写：DXF 导入/导出、原生图形 JSON、AutoCAD R12 DWG 读取、经 ACadSharp 的 DWG 接口 |
| `src/BkCad.Imaging` | 图片处理：PNG/JPG/BMP/GIF/WebP 编解码、缩放、旋转、翻转、裁剪、批注绘制、压缩与合并（SkiaSharp） |
| `src/BkCad.App` | WPF 桌面外壳：启动选择器、通知区托盘图标、单实例与多窗口管理、PDF 工作区（WebView2）、2D 绘图画布、3D 工作区（`src/BkCad.App/ThreeD`）与画图工作区（`src/BkCad.App/Paint`） |
| `src/BkCad.PdfApp` | PDF 编辑器 Web 应用（原生 JavaScript + PDF.js + pdf-lib），构建产物位于 `dist`，由 WebView2 工作区加载 |
| `src/BkCad.ThreeD` | 3D 引擎：基于 OpenCascade（经 NetOcc）的仅导入模型构建器、测量、剖切与质量属性、STEP/IGES/STL 导出、STEP/IGES/STL/SolidWorks 导入 |
| `tests/BkCad.Tests` | 对应上游 vitest 套件的 xUnit 测试 |
| `tests/BkCad.ThreeD.Tests` | 3D 建模引擎的 xUnit 测试 |
| `tests/BkCad.PdfUi.Tests` | PDF 工作区（WebView2 + 真实界面）冒烟测试 |
| `installer` | WiX 安装包项目：生成按计算机（perMachine）安装、可选安装目录的 MSI 安装程序 |

## 构建与测试

需要 .NET 10 SDK（`BkCad.App` 外壳仅支持 Windows）。

```sh
dotnet build BkCad.slnx
dotnet test tests/BkCad.Tests/BkCad.Tests.csproj
dotnet test tests/BkCad.PdfUi.Tests/BkCad.PdfUi.Tests.csproj
dotnet run --project src/BkCad.App
```

`tests/BkCad.PdfUi.Tests` 是通过 WebView2 驱动真实界面的 PDF 工作区冒烟测试（打开 PDF、添加中文文本、保存、宿主桥接保存/读取/重命名及中文错误提示），需要 WebView2 运行时（Windows 11 已自带）；缺少运行时会自动跳过。

PDF 工作区核心逻辑（文档编辑、拆分命名、批注、表单、对比报告中文化等）使用 Vitest 测试，需要 Node.js ≥ 22.12：

```sh
cd src/BkCad.PdfApp
npm ci
npm test
```

测试通过无界面测试装置驱动编辑器：在命令行输入命令并应答提示，因此无需界面即可验证完整的命令/几何行为。测试套件与上游 vitest 文件一一对应：每个 C# 测试文件都注明了它来自哪个参考文件。

构建 Windows 安装包（WiX 工具集经 NuGet 自动还原，需要 .NET 10 SDK）：

```sh
dotnet publish src/BkCad.App/BkCad.App.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o artifacts/publish/win-x64
find artifacts/publish/win-x64 -name '*.pdb' -delete
dotnet build installer/BkCad.Installer.wixproj -c Release
```

生成的 `BkCad-<版本>-win-x64-setup.msi` 位于 `installer/bin/Release/` 下。

### 更新源（公司网络可达的镜像）

应用检查更新时先请求 `https://app.bkerp.cn/bkcad/latest.json`（超时 5 秒），失败再回退 GitHub Releases（`BKCad_UPDATE_API` 环境变量可覆盖检查地址）。该地址由服务器 `120.79.209.224` 上的 `bkupdates` 容器提供静态文件（宿主目录 `/srv/app/bkupdates`，`compose/docker-compose.yml`），经网关 nginx 的 `app.bkerp.cn` 站点 `/bkcad/` 路径反代，HTTPS 复用现有证书；下载页为 `https://app.bkerp.cn/bkcad/`。

- 发版时直接把 `BkCad-<版本>-win-x64-setup.msi` 上传到服务器发布（不再从 GitHub 同步，原 `sync.py` 的 cron 定时任务已于 2026-12-18 停用）：把 MSI 和可选的更新说明文本传到服务器后运行 `python3 /srv/app/bkupdates/publish.py <msi 路径> <版本号> [更新说明文本文件]`。`publish.py` 把 MSI 放入 `/srv/app/bkupdates/site/`、删除旧版 `BkCad-*.msi`，并生成与 GitHub release API 同结构的 `latest.json`（`html_url` 指向下载页）。
- 发布后可用 `https://app.bkerp.cn/bkcad/latest.json` 和 `BkCad-<版本>-win-x64-setup.msi` 的 HEAD 请求核对版本与文件大小。
- 已装在公司电脑上的 1.0.0.4 及更早版本只认 GitHub，需要一次性安装 1.0.0.5 或更新版的 MSI；之后的新版本即可在应用内收到升级提示并从镜像地址下载。

## 来源与署名

上游源码以本地副本形式放在 `reference/everything` 下（已加入 git 忽略；该目录保留自己的历史）。每个移植自上游的文件都以如下注释开头：

```csharp
// Ported from reference/everything/src/cad/... (AGPL-3.0-only).
```

上游项目采用 AGPL-3.0-only 许可证；BkCad 是其衍生作品，同样以该许可证发布（见 `LICENSE`）。

上游中直接测试浏览器外壳的用例（DOM 对话框、WebGL 批处理布局、localStorage/IndexedDB 持久化、登录、功能区、导出）没有做无界面移植；这些部分在 WPF `App` 层实现时另行覆盖。

## 当前状态（1.0.5.11）

- 内核、几何、渲染接缝和编辑引擎：已移植，完整无界面测试套件（662 项）全部通过；3D 引擎测试另有 287 项，图片处理测试 45 项，邮件工作区测试 90 项（含配置漫游与模块开关）。
- 格式支持：原生 JSON（`.bkcad`）、DXF 读写、AutoCAD R12 DWG 读取；DWG 经 ACadSharp 处理。DXF/DWG 导入会保留块参照的属性文字，并在打开后汇总提示未支持的实体、标注与图纸空间对象。
- 打印/输出：打印计算（纸张尺寸、布满/标准比例、边距、居中、单色、线宽、虚线样式、背景）以及 SVG、PDF 1.4 和 PNG 输出，外加 DWG/DXF 导出。打印对话框带实时预览、范围/显示/窗口区域拾取和持久化设置；导出对话框按格式选择选项。
- 应用外壳：画布 + 命令行 + 右键菜单；右侧停靠属性面板（按对象类型编辑字段、当前/视图属性）、图层管理器（新建/重命名/删除/置为当前、开/关、冻结、锁定、打印、颜色、线型、线宽、透明度、说明）和图块面板（缩略图、搜索、插入、重命名/删除未使用图块、插入图块选择器）。
  应用对话框：图形单位、草图设置、设置、文字样式、标注样式、线型、快速选择、清理未使用项、帮助、键盘快捷键、导出和打印；每个对话框的修改都在一个事务内生效。
- 持久化与恢复：设置、主题、停靠状态、打印设置以及打开的图形及其视图保存在 `%AppData%\BkCad`（可用 `BKCad_DATA` 覆盖目录）。图形变更 1.5 秒后生成恢复副本；同一时间只有一个窗口持有会话，下次启动时重新打开这些图形（有未保存修改的保持未保存标记，损坏的恢复副本会给出提示）。关闭窗口会真正关闭，对有未保存修改的 PDF、图片和 2D 图形先逐个询问是否保存（3D 不提示）；关闭最后一个窗口时收进通知区域托盘图标（文档保持打开），最小化窗口同样收进托盘，只有托盘菜单的“退出”才退出程序。
- 剪贴板与拖放：COPYCLIP/CUTCLIP/COPYBASE 同时将对象及其依赖的定义以 `web-cad-clipboard:` JSON 格式写入系统剪贴板（沿用原版格式，因此对象可在 BkCad 与浏览器版之间互通），PASTECLIP 优先读取系统剪贴板，读不到时退回应用内副本。在命令行输入时 Ctrl+C/X/V/A 保留给文本框；在命令提示符下 Ctrl+V 粘贴文字而不是对象。从资源管理器拖入的文件按“打开”对话框的方式打开：只接收 `.dwg`/`.dxf`/`.cad`，已打开的文件会切到前台，未改动过的空图形会被替换。
- 3D 工作区：对上游参数化应用的选择性移植。3D 引擎位于 `src/BkCad.ThreeD`，有独立的 xUnit 测试（`tests/BkCad.ThreeD.Tests`）。STEP 装配体导入保留零件结构与位置偏移，重建（旋转、对齐、编辑）在后台构建器上执行，视口保持响应。特征建模及其内核、草图编辑器与求解器、设计树、装配编辑、CAM、FEA、工程图视图、曲面、焊件、助手、分享和钣金未纳入移植。WPF 3D 工作区（`src/BkCad.App/ThreeD`，通过标题栏的 ERP | PDF | PIC | 2D | 3D | MAIL 切换进入）包含标题栏搜索、功能区（评估 / 视图 / 装配）、视口视图工具栏与提示条、PropertyManager 宿主、测量与剖视图面板（评估 → 测量提供 9 个专用测量工具：点到点、点到线、点到面、线到线、线到面、面到面、半径、直径、角度，拾取时只选中对应类型的对象，点到面与线到面按面的法线方向测量）、一键测量、居中到原点、一键对齐、绕 Z 轴旋转、STEP/IGES/STL 导出与 STEP/IGES/SolidWorks 导入，以及材料、属性、选项、质量属性、外观、快捷键和关于对话框，界面全部为简体中文。视口由 CPU 光栅器绘制，硬件可用时自动切换到 D3D11 后端（只在实测更快时切换，输出与光栅器逐像素一致）；边线叠加为每条边按世界距离向观察者前移（平面间的直边不前移，曲线边取网格弦高容差），隐藏边不会在薄壁后方透出。装配体显示 STEP 文件中的零件与面颜色；着色带程序化环境反射，视口背景为纵向渐变；打开装配体时分阶段绘制已完成的部件并显示重建进度；装配体一次性按 XCAF 读入，面的描述、包围盒、命名与网格划分按面并行计算，同一零件被多个实例引用时只计算一次并按位姿复用，打开 STEP 文件时显示读取进度（“正在读取 文件名... N%”）；在左侧装配树中点击部件会在视口中高亮对应几何并淡化其余部件，在绘图区点选面、边或顶点时装配树同步高亮对应部件并展开、滚动到可见位置；装配树标题栏提供“全部展开 / 全部折叠”按钮，右键菜单可“隐藏其他 / 显示其他”；子装配体与叶子零件一样可以单独打开为零件窗口。3D 工作区支持模块内多窗口：从装配体打开的部件各自在新窗口中显示，装配体窗口保持不变，可用标签栏或 Ctrl+Tab 切换，“返回装配体”切回原窗口；打开部件复用装配体已构建的几何数据，切换网格质量只重新划分网格。“文件 → 打开”、标题栏“打开”、起始页“打开”和 Ctrl+O 共用同一条 `open` 命令，都直接弹出系统文件对话框；关闭或打开新文件不提示保存。
- 工作区与启动器：BkCad 启动时先显示引导页：“打开”、ERP 与 EMAIL 三个同尺寸按钮上下排列在最左侧（ERP 直接进入 ERP 工作区，EMAIL 直接进入邮件工作区），新建 PDF、新建 DWG、新建图片竖排在其右侧，截图、截屏翻译、记事本、计算器四个小工具竖排在最右侧；各按钮使用各自的配色（打开为蓝色渐变主按钮，其余为淡彩底色、彩色图标徽章和同色文字），背景带柔和渐变光晕，适配浅色 / 深色主题；点击“打开”后按所选文件的类型进入对应工作区；命令行传入受支持的文件路径时直接打开该文件；在同一个窗口内通过标题栏在六个工作区之间切换：PDF 编辑器（`src/BkCad.PdfApp` 中的 Web 应用，构建到 `dist`，由进程内虚拟主机提供给 WebView2 面板，打开与保存通过桌面外壳完成；顶部功能区，左侧为页面、大纲、批注等面板（面板顶部为横向文字标签页）；整理页面使用页面面板多选，页面功能区作用于所选缩略图；打开 PDF 默认进入纯阅读视图，只显示页面、翻页控件和“编辑”按钮，阅读时标题栏隐藏编辑菜单与保存/放弃/重做；未嵌入字体的提示列出实际使用的替代字体（标准 14 字体除外））、2D 绘图应用、3D 工作区和画图工作区（`src/BkCad.App/Paint`，基于 `src/BkCad.Imaging`，支持 PNG/JPG/BMP/GIF/WebP 的查看、旋转、翻转、调整大小、裁剪、文字/箭头/高亮/编号/马赛克/模糊批注、批量压缩、合并与导出；打开图片同样默认进入查看视图，只显示图片和“编辑”按钮，视图菜单提供“查看模式”开关）、邮件工作区（`src/BkCad.App/Mail` 与 `src/BkCad.MailApp`，基于 Puter Mail 的邮件 Web 应用运行在 WebView2 中，界面为简体中文，经 IMAP 收件、SMTP 发件；未配置账号时直接进入空收件箱列表；标题栏文件 / 编辑 / 视图 / 工具 / 帮助菜单和主页 / 视图功能区与其它工作区一致；在“文件 → 账号设置...”中打开账号管理：可添加、编辑、移除多个邮箱账号并设为当前，切换当前邮箱后直接进入对应收件箱，标题栏和邮件页右上角的账号菜单也可切换；同一对话框中还可设置本地邮件存放文件夹与大小上限（所有账号共用，默认 10 GB，超出时只清理最早的本地缓存副本，服务器邮件不受影响）以及最近读取封数（默认 100，范围 1–10000；文件夹先列出最近 10 封，其余每批 10 封、间隔约 1 秒继续同步），密码用 Windows DPAPI 加密保存）、ERP 工作区（`src/BkCad.App/Erp`，在 WebView2 中打开公司 ERP 网站 `https://bkerp.cn/`，标题栏菜单提供刷新、ERP 首页、在浏览器中打开以及上传本地配置 / 下载云端配置；在 ERP 页面勾选“记住我”登录后客户端取得登录会话，自动把设置、主题、语言、快捷键、截屏翻译开关、打印默认设置和邮箱账号等配置同步到云端，在其它电脑登录同一账号即可恢复；配置漫游由 `src/BkCad.App/Roam` 实现，启动时同步、修改后防抖上传，登录令牌用 Windows DPAPI 加密保存）。六个工作区统一使用与 3D 相同的标题栏：左侧为应用图标、模式名（ERP / PDF / PIC / 2D / 3D / MAIL）和文件 / 编辑 / 视图 / 工具 / 帮助菜单，其后是打开、关闭、保存、放弃、重做等快捷图标，中间显示文档名与编辑状态（已保存 / 已编辑），右侧为命令搜索、主题、帮助和模式切换；各工作区下方保留自己的功能区。各界菜单保持一致：工具菜单末尾统一是“选项...”，标题栏也有同样的齿轮快捷图标（与 3D 一样在窗口较窄时隐藏）；2D 原来的“设置”改名为“选项...”，各工作区共用同一个选项卡式选项对话框（常规 / 主题 / 翻译 / 2D / 3D / 邮箱）：常规设置语言与功能模块开关（可分别关闭 3D、PDF、PIC、MAIL、ERP 和截屏翻译，关闭后从标题栏模式切换、启动页、托盘菜单和文件打开中隐藏，并随配置漫游同步），主题设置系统/浅色/深色，翻译设置截屏翻译开关与快捷键，2D 页设置交互与显示并提供“草图设置...”入口，3D 页设置默认单位、图像质量与鼠标滚轮缩放方向，邮箱页直接管理邮箱账号、本地存储与最近读取封数。六个模式名统一为英文缩写 ERP / PDF / PIC / 2D / 3D / MAIL（原“画图”改为 PIC），标题栏模式切换按此顺序排列。PDF 与画图工作区支持模块内多窗口：每个打开的文档或图片在各自的窗口标签中（标签栏或 Ctrl+Tab 切换），打开新文件新增窗口而不替换当前内容，画图每个窗口保留各自的编辑历史、工具和视图。PDF、2D 和画图关闭前如有未保存修改会提示。
- 托盘与多窗口：同一时间只运行一个实例（按数据目录和登录会话区分）；再次启动或双击文件会交给已运行的实例，在新窗口中打开（已打开的文件只切回原窗口）。关闭窗口会真正关闭（有未保存的修改先提示保存）；关闭最后一个窗口时改为收进通知区域托盘图标（文档保持打开，可在托盘中恢复），最小化窗口同样收进托盘；单击托盘图标恢复最近窗口，右键菜单列出已打开的窗口，并可新建窗口、启动截图/截屏翻译/记事本/计算器或退出。截屏翻译默认快捷键 Alt+D（可在“选项 → 快捷键”中更改）：框选屏幕区域后识别其中的文字（Windows OCR）并经必应翻译显示译文；托盘菜单可勾选“启用截屏翻译”，并提供“在线翻译”窗口（中英互译，Ctrl+Enter 翻译）。
- 界面外观：应用标志、图层与特性面板的颜色色块均为矢量绘制；自定义颜色选择器和消息框为自绘圆角界面，跟随浅色/深色主题；界面字体统一为内置的思源黑体（Noto Sans SC，随 `pdf-app/fonts` 分发），2D、3D、画图与 PDF 工作区在未安装该字体的电脑上也使用同一字体显示。
- 版本与更新：应用图标和 1.0.5.11 版本信息已嵌入 `BkCad.App.exe`。启动时更新器每天最多检查一次：先请求公司更新源 `https://app.bkerp.cn/bkcad/latest.json`（5 秒超时），失败再回退 GitHub Releases（`BKCad_UPDATE_API` 可覆盖检查地址），全部失败时保持静默；发现新版本时提供“前往下载 / 稍后 / 跳过此版本”（跳过的版本不再提示），“前往下载”打开更新源给出的页面（镜像源指向 `https://app.bkerp.cn/bkcad/`）。版本变化后的首次启动显示更新内容；上次运行版本与跳过的版本保存在 `%AppData%\BkCad\update.json`。“检查更新...”和“关于 BkCad”位于 2D 应用菜单与 3D 帮助菜单中。
- 安装与升级：安装程序在升级前会先关闭正在运行的 BkCad（`taskkill /F /IM BkCad.App.exe`），不再出现文件被占用、需要重启的提示；并在安装前清理安装盘与系统盘残留的 `Config.Msi` 回滚目录，修复安装或修复时可能出现的 error 1926。新版本安装包会检测到已安装的旧版本并先卸载再安装，安装路径默认沿用上次选择的目录（记录在 `HKLM\Software\BkCad\InstallDir`；1.0.0.7 及更早版本没有记录该值，按 `BkCad.App.exe` 的组件位置找到原目录），命令行传入 `INSTALLFOLDER=` 时以命令行为准。Windows Installer 比较产品版本只看前三段（第四段被忽略），所以 1.0.0.4–1.0.0.7 互相不会被当作升级（会并列出现在“应用和功能”中）；从 1.0.1.0 起版本号在前三段递增，安装 1.0.1.0 时会一并清理这些旧版本的登记。安装包的 `MajorUpgrade` 设置了 `AllowSameVersionUpgrades`，前三段相同的版本（如 1.0.5.1 → 1.0.5.2）也按升级处理：先卸载旧版再安装新版；代价是前三段相同的旧安装包不会再被“已安装更新版本”拦截。
- 本地化：整个界面提供简体中文——功能区、菜单、命令行提示与消息、面板、对话框和帮助文本。首次运行时跟随 Windows 界面语言（可用 `BKCad_DATA/lang.txt` 覆盖），可在 设置 → 语言 中切换。代码和测试仍以英文为主：显示文本在绘制/创建时经 `BkCad.Editor.Loc` 翻译（`Loc.T` 精确查找，`Loc.F` 用于拼接字符串），词典位于 `src/BkCad.Editor/Localization/`（`TranslationsZh*.cs`）；新增一条只需一行 `m["English"] = "中文";`。

## 许可证

GNU Affero General Public License v3.0（`AGPL-3.0-only`），见 `LICENSE`。
