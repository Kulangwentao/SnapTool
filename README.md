# SnapTool —— Ctrl+右键 截图 / OCR 小工具

主程序是单文件 exe（约 184 KB，含多尺寸图标），依赖 Windows 自带的 .NET Framework 4.8，**不需要安装 .NET 运行库**。
OCR 用的 PaddleOCR 模型与 ONNX Runtime 随包附带，**完全离线**，断网也能识别。

运行环境：Windows 10 / 11 64 位（本机 200% 缩放下已验证）。

## 界面

按 **Ctrl + 鼠标右键**，光标旁弹出功能面板：

![功能面板](docs/screenshots/01-panel.png)

框选识别后得到的 OCR 结果窗口，文字可直接编辑、撤销，也能一键合并多行：

![OCR 识别结果](docs/screenshots/02-ocr.png)

## 安装（推荐用安装包）

下载 `SnapToolSetup.exe`，双击即可安装：

1. 安装位置可以自己改，默认是 `%LocalAppData%\Programs\SnapTool`（当前用户目录，不需要管理员权限）；
   点"浏览…"可以选到 `D:\Tools` 这类自定义位置，程序会自己在后面补一层 `SnapTool` 目录。
2. 三个选项默认都是勾上的：**在桌面创建快捷方式**、**开机自动启动**、**安装完成后立即运行**。
3. 装完会在"设置 → 应用 → 已安装的应用"里出现 SnapTool，卸载直接在那里点，
   或者运行安装目录里的 `Uninstall.exe`。卸载不会删除你已经保存的截图。

安装包本身约 17.9 MB，已包含 exe、OCR 模型和运行库，装完不用再下别的东西。
也支持命令行静默安装：`SnapToolSetup.exe /S /D=D:\Tools\SnapTool`。

## 便携版（免安装）

把整个文件夹拷到任意位置即可（不要只拷 exe），目录里必须有：

```
SnapTool.exe
models\   → det.onnx / rec.onnx / ppocr_keys_v1.txt（约 15 MB，OCR 模型与字典）
lib\      → onnxruntime.dll 等 6 个运行库
```

双击 `SnapTool.exe` 运行。首次识别会加载模型（约 0.7 秒），之后一次识别约 0.2～0.3 秒；
闲置 90 秒后自动释放模型内存，常驻内存回落到 50 MB 左右。

## 使用方法

1. 双击 `SnapTool.exe`，托盘出现蓝色取景框图标。双击托盘图标也可直接截图。
2. 在任意程序里按 **Ctrl + 鼠标右键**，光标旁弹出功能面板（截图、OCR 两格可用，另两格为后续功能占位）。
3. 点"截图"后整屏变暗、光标变十字，按住左键框选，松开即得到贴图；框选时右键或 Esc 取消。
4. 贴图会**原地出现在刚才框选的位置**（大小与选区一致，四周带阴影边框），不会跳到光标处。
5. 贴图窗口的操作：

| 操作 | 效果 |
| --- | --- |
| 左键拖动 | 移动贴图 |
| 滚轮 | 以光标为中心放大 / 缩小（0.08×～8×） |
| 双击 | 关闭贴图，并把当前图（含标注）放进剪贴板 |
| Ctrl + 左键拖动 | 把图片拖成文件，松手处就是保存位置（资源管理器窗口 / 桌面都行） |
| 右键 | 弹出工具菜单：画笔、直线、方框、箭头、颜色、线宽、撤销、另存为… |
| Ctrl+Z | 撤销上一笔 |

6. 截完图会立刻进剪贴板，可直接 Ctrl+V 粘贴；加了标注后双击关闭时，剪贴板会更新为带标注的版本。

## 功能二：OCR 文字识别

点面板里的"OCR"格，屏幕变暗后框选要识别的区域，松手即开始识别，结果显示在一个可编辑的文本窗口里：

- 按原图**分行**显示，可以直接在框里改字。
- 工具条：**撤销 / 下一步**（重做）、**合并多行**（把所有行重排成一段，自动换行）、
  **英文标点 / 汉语标点**（一键把全篇标点换成英文或中文标点）、**复制**（复制全部文字）。
- 标题栏右侧：**置顶**（默认不按下，按下后窗口始终在最前）、最小化、最大化、关闭。
- 窗口本身带一圈外阴影和一条黑色细边框，压在白底界面上也能看清边界（最大化时自动去掉）。
- 标题栏颜色跟系统走：开了"在标题栏和窗口边框上显示强调色"就变成强调色，否则按浅色/深色主题取标准标题栏色；改系统设置后无需重启，窗口会自己重刷。
- 正文、工具条、状态栏也跟随系统的浅色/深色主题，深色下整体是深灰底 + 浅色字。
- 快捷键：Ctrl+Z 撤销、Ctrl+Y 或 Ctrl+Shift+Z 重做、Ctrl+A 全选、Esc 关窗。
- 撤销按"停顿"合并：连续输入停顿约 0.8 秒算一次编辑，不会一个字一条记录。

识别范围是中英混排，对屏幕文字（文档、网页、聊天记录、扫描件截图）效果好；
字形相近的字符偶尔会错，例如 `l` 与 `1`、`O` 与 `0`，直接改一下即可。

## 文件保存位置

- **Ctrl+拖拽出文件**：落在哪个文件夹就存到哪个文件夹；拖到桌面就存桌面。若松手处没有程序接收文件，自动存到默认目录。
- **默认目录**：`图片\SnapTool截图\`，文件名形如 `截图_20261209_213045.png`。
- 拖拽时先在 `%TEMP%\SnapTool\` 生成临时文件，落盘后立刻删除；超过 6 小时的残留会自动清理。

## 其它

- 右键托盘图标：截图、OCR 识别文字、开机自动启动（写 HKCU 的 Run 项）、打开截图目录、**关于 SnapTool（显示版本号，里面可打开日志）**、退出。
- 关闭程序请用托盘菜单里的"退出"，直接结束进程也可以。
- 若 Ctrl+右键 突然没反应（低级钩子被系统静默卸掉），程序每 20 秒自检一次会自动重装，无需重启。

## 运行日志（排查卡顿 / 自动退出）

程序会把运行情况和错误写进日志，出问题时把日志发出来就能定位：

- **位置**：**程序目录下的 `logs` 文件夹**（如 `D:\Program Files\SnapTool\logs\SnapTool-yyyyMMdd.log`），便携版拷贝走也带着日志，又不会把 exe 目录塞满。托盘右键 →「关于 SnapTool」→「打开日志」可直接打开并选中当天文件。
- **保留**：按天一个文件，**只保留最近两天（今天 + 昨天）**，更早的启动时和跨天时自动删除，日志不会越积越多。
- **例外**：如果程序被装到没有写权限的目录（例如 `C:\Program Files` 且当前用户不是管理员），会自动退回 `%LOCALAPPDATA%\SnapTool\logs`，并在日志开头写一条 `[W] 程序目录不可写，日志改存到 …`。
- **单个文件上限**：超过 4 MB 自动续到 `-2`、`-3`，配合两天的保留期，不会无限涨。
- **每条都带**：时间、级别（I/W/E/F）、本次运行了多久、线程号。对照时间轴就能看出"第几秒、在哪个线程上出的问题"。

日志里会记录这些内容：

| 内容 | 例子 / 用途 |
| --- | --- |
| 启动环境 | 版本号、exe 路径、PID、32/64 位、系统版本、CLR 版本、屏幕与 DPI、开机自启状态、OCR 运行库/模型是否齐全 |
| 上次是否正常退出 | 启动时发现上次没走正常退出流程，会写一条 `[W] 检测到上次运行没有正常退出…` |
| 系统崩溃记录 | 同时抄录 Windows 事件日志里最近 7 天 SnapTool 的崩溃/挂起记录（"莫名退出"最直接的证据） |
| 操作时间轴 | Ctrl+右键弹出菜单、开始框选、框选完成（尺寸/位置）、贴图打开、OCR 开始/完成（行数与耗时）、内存回收 |
| 卡顿 | UI 线程被卡住时记 `[W] UI 线程被卡住约 xxx ms`；后台每 5 秒探活一次，超过 3 秒没响应记 `[W] UI 线程超过 3 秒无响应`，恢复后补一条 `[I] UI 线程已恢复响应` |
| 资源占用 | 每次回收内存后记工作集、私有内存、句柄数、线程数，用来判断是不是越用越胀 |
| 异常 | 界面线程/后台任务/进程级未处理异常，全部记完整堆栈；钩子被重装、启动失败等也在这里 |

想看更细的分段耗时（OCR 加载/检测/识别各多少毫秒），把环境变量 `SNAPTOOL_LOG_DEBUG` 设为 `1` 再启动即可。

## 版本 2.1.2 改了什么

- 托盘菜单新增「关于 SnapTool（v2.1.2）」，弹一个简单窗口显示版本号、联系邮箱和项目主页，版本号取自程序集，只有 `src/AssemblyInfo.cs` 一处需要改。
- 运行日志从 `%LOCALAPPDATA%\SnapTool\logs` 改为**程序目录下的 `logs` 文件夹**，不再单独占用用户目录；程序目录不可写时才退回去。
- 日志**只保留最近两天**（今天 + 昨天），启动时与跨天写新文件时各清理一次，目录不会越积越多。
- 托盘里去掉「查看运行日志」，日志入口只留在「关于」窗口的「打开日志」按钮上。

## 版本 2.1.1 修了什么（卡顿）

2.1.0 在有的机器上「截图后贴图半天才出来、拖动和双击关闭都很卡」。日志里量到的是 UI 线程卡住 2.6~3.4 秒，追下去是三个原因，现在都改掉了：

| 原因 | 现象 | 改法 |
| --- | --- | --- |
| 剪贴板用了 WPF 的 `Clipboard.SetImage`（走 OLE，要大图所有者线程响应消息） | 单次写入阻塞 **5190 ms**，期间剪贴板还被锁住，别的程序也读不到 | 改为直接调 Win32 写 `CF_DIB` + `CF_BITMAP` + `PNG` 三种格式，**6 ms** 完成，并挪到独立后台线程 |
| 空闲回收时调了 `EmptyWorkingSet` | 工作集被压到 **1 MB**，下一次拖动要重新从页面文件读回来，卡 2~3 秒 | 不再清工作集，只做 GC，且放到后台线程 |
| 贴图窗口渲染开销偏大（恒定 `HighQuality` 缩放 + 拖动时逐帧重算 18px 阴影） | 拖动掉帧 | 1:1 时用 `NearestNeighbor`，缩放时才用 `Linear`；拖动期间临时摘掉阴影，松手挂回；位置没变就不动窗口 |

实测（同机、600×375 选区）：贴图从 **5.3 秒 → 0.10 秒**，关闭从 284 ms → 27 ms，拖动期间无 UI 卡顿告警。

顺带修了一个截图隐患：抓屏后 `BitmapSource.Create` 直接引用了 GDI+ 的像素指针，`UnlockBits` 之后那块内存不再受控，极端情况下会拿到空白图。现在先把像素复制到托管数组再建图。

## 目录结构

```
SnapTool/
├─ build/SnapTool.exe     编译产物（连同 models\ 与 lib\ 一起使用）
├─ build/models/          OCR 模型：det.onnx、rec.onnx、ppocr_keys_v1.txt
├─ build/lib/             ONNX Runtime 及其依赖
├─ build.ps1              一键编译脚本（自动附带模型与运行库）
├─ app.manifest           DPI 感知（PerMonitorV2）声明
├─ src/
│  ├─ Program.cs          入口、单实例、异常埋点
│  ├─ AboutWindow.cs      「关于」窗口（版本号/邮箱/主页）与程序信息 AppInfo
│  ├─ Log.cs              统一运行日志（滚动、崩溃检测、事件日志抄录、UI 卡死探测）
│  ├─ AssemblyInfo.cs     版本号（2.1.2），属性页、日志与「关于」窗口里都能看到
│  ├─ AppShell.cs         托盘、钩子分发、截图/OCR 流程、内存回收
│  ├─ MouseHook.cs        全局鼠标/键盘低级钩子（独立线程 + 自愈）
│  ├─ FunctionMenuWindow.cs  Ctrl+右键 功能面板
│  ├─ CaptureController.cs   抓屏、多屏遮罩、裁剪
│  ├─ ScreenOverlayWindow.cs 遮罩层绘制（压暗/选区/尺寸提示）
│  ├─ PinWindow.cs        贴图窗口（移动/缩放/关闭/拖拽/右键菜单）
│  ├─ PinCanvas.cs        画布与四种标注图形
│  ├─ OcrEngine.cs        PaddleOCR 离线识别（DB 检测 + CTC 解码）
│  ├─ OcrResultWindow.cs  OCR 结果文本窗口（撤销/重做/合并/标点/复制）
│  ├─ ClipboardService.cs 异步写剪贴板（Win32 DIB/BITMAP/PNG，绕开 OLE 卡顿）\r\n│  ├─ ImageIO.cs          落盘、临时文件、剪贴板（同步版仅供自检）
│  ├─ Native.cs           Win32 封装
│  └─ TestHarness.cs      自检（--selftest / --uitest / --ocrtest）
├─ installer/
│  ├─ Setup.cs            安装程序（自解压 payload，可选目录/快捷方式/开机启动）
│  └─ Uninstall.cs        卸载程序（随安装包一起放进安装目录）
├─ build-installer.ps1    打包安装包 → build\SnapToolSetup.exe
└─ SnapTool.csproj        VS 工程（可选）
```

## 图标

exe 内嵌 `assets\SnapTool.ico`（编译时 `/win32icon`），托盘图标也直接取 exe 里这一个，
所以资源管理器、任务栏、托盘三处是同一个图。图案为蓝渐变圆角底板 + 白色取景框四角 + 中心圆点。

图标不是缩放 AI 大图，而是 `tools\MakeIcon.cs` 用 GDI+ 按矢量参数**逐尺寸重绘**，一共 10 个尺寸
（16/20/24/32/40/48/64/96/128/256），小尺寸自动简化：≤24 只留中心实心点、≤48 不画圆环、
≥128 用 PNG 压缩存储（否则 256 的位图会白占 260 KB）。整个 ico 约 94 KB。

改图标配色或形状后重新生成：

```powershell
csc /target:exe /r:System.dll /r:System.Drawing.dll /out:%TEMP%\MakeIcon.exe tools\MakeIcon.cs
%TEMP%\MakeIcon.exe assets      # 重写 assets\SnapTool.ico 与 4 张预览图
.\build.ps1                    # 重新编译，图标才会进 exe
```

换图标后如果资源管理器还显示旧图，那是 Windows 图标缓存，改个文件名或清
`%LocalAppData%\IconCache.db` 即可。

## 重新编译

```powershell
.\build.ps1            # 编译到 build\SnapTool.exe
.\build.ps1 -RunSelfTest   # 编译后跑一次无界面自检
.\build-installer.ps1      # 再打包出 build\SnapToolSetup.exe（安装包）
```

脚本直接用 Visual Studio 2022 自带的 Roslyn 编译器 + .NET Framework 4.8 运行时程序集，
不需要装 .NET SDK，也不需要目标框架包。换机器时若 VS 装在别的路径，脚本里有候选列表。

安装包同理不依赖 Inno Setup / NSIS：`build-installer.ps1` 把程序文件压成 `payload.zip`，
用 `/resource` 塞进 `Setup.cs` 编译出的 exe 里，安装时再解压，所以未压缩前只有一个自解压 exe。

## 运行期依赖（不在仓库里）

仓库只放源码。`lib\` 与 `models\` 体积大（约 26 MB），按下面清单自行放到对应目录即可，
`build.ps1` 会自动把它们复制到 `build\` 下。

`lib\`（ONNX Runtime 及其 netstandard 依赖）：

| 文件 | 来源 |
| --- | --- |
| `Microsoft.ML.OnnxRuntime.dll` | NuGet `Microsoft.ML.OnnxRuntime` 1.16.3 的 `netstandard2.0` |
| `onnxruntime.dll`（x64） | 同上，`runtimes\win-x64\native\` |
| `System.Memory.dll` 4.5.5 | NuGet `System.Memory` |
| `System.Buffers.dll` 4.5.1 | NuGet `System.Buffers` |
| `System.Numerics.Vectors.dll` 4.5.0 | NuGet `System.Numerics.Vectors` |
| `System.Runtime.CompilerServices.Unsafe.dll` 4.5.3 | NuGet `System.Runtime.CompilerServices.Unsafe` |
| `vcruntime140.dll`、`vcruntime140_1.dll`、`msvcp140.dll`（另含 `msvcp140_1.dll`、`msvcp140_2.dll`） | 系统 `C:\Windows\System32`，随程序一起分发（app-local 部署），供**没装 VC++ 运行库的电脑**使用 |

`models\`（PaddleOCR PP-OCRv4 mobile，也可换成其它同结构模型）：

| 文件 | 来源 |
| --- | --- |
| `det.onnx` | ModelScope `RapidAI/RapidOCR` 的 `ch_PP-OCRv4_det_mobile.onnx`（约 4.7 MB） |
| `rec.onnx` | 同上的 `ch_PP-OCRv4_rec_mobile.onnx`（约 10.9 MB） |
| `ppocr_keys_v1.txt` | PaddleOCR 仓库 `ppocr/utils/ppocr_keys_v1.txt`（6623 行字典） |

缺 `models\` 时截图功能照常可用，只有 OCR 会提示模型缺失。

## 开发说明

本项目在**豆包工作台（Doubao Workbench）**里以人机结对的方式完成：功能取舍、界面打磨、
图标绘制、截图与文档，都是对话中一轮轮迭代出来的结果。几个实现上的选择：

- 界面用**纯 C# 代码**构建，不写 XAML，整个程序只有源码，没有设计器生成的文件；
- 构建不依赖 .NET SDK，`build.ps1` 直接调用 VS2022 自带的 Roslyn `csc.exe` 加 .NET Framework 运行时程序集；
- 图标由 `tools\MakeIcon.cs` 按矢量参数**逐尺寸重绘**（不是缩小大图），小尺寸会自动简化细节；
- 文字识别用 PaddleOCR 的 PP-OCRv4 ONNX 模型本地推理，检测 + 识别全部在本机完成，不联网。

## 已知限制

- 多显示器、且各屏缩放比例不同时，贴图窗口在跨屏移动后尺寸会有偏差（框选截图本身是准确的）。
- 框选可以跨屏，但选区只显示在起始的那块遮罩上。
- 面板不夺取前台焦点，所以点击面板本身不会把输入焦点从你正在用的程序抢走。
- OCR 对**中文与英文/数字紧挨着的位置**偶尔会漏掉中间的空格（识别模型本身不输出空格），
  文字不会错，只是排版上要紧一点，需要的话手动敲一个空格即可。
- 竖排文字、艺术字、极小字号（低于屏幕 9 号字）识别率明显下降。

## 换电脑后 OCR 用不了怎么办

OCR 依赖 ONNX Runtime，它的原生 dll 又依赖 VC++ 运行库，所以"自己电脑上好好的、拷到别的电脑就报错"绝大多数是下面两种情况：

- **报 `'Microsoft.ML.OnnxRuntime.NativeMethods' 的类型初始值设定项引发异常`**：
  那台电脑没装 VC++ 2015-2022 运行库。本版本已把 `vcruntime140.dll`、`vcruntime140_1.dll`、
  `msvcp140.dll` 一起放在程序目录里，只要**整个文件夹**一起拷过去就不会再犯。
- **报 `缺少 OCR 运行库…` / `缺少 Visual C++ 运行库…`**：
  说明只拷了 `SnapTool.exe` 一个文件。请把 `lib\` 里的 dll 和 `models\` 里的三个模型文件
  放到和 exe 同一个目录（安装包和压缩包默认就是这种结构）。

还是不行就跑一次自检，日志会写明卡在哪一步：

```powershell
.\SnapTool.exe --ocrtest
```

想彻底避开环境问题，就给那台电脑装上 **Microsoft Visual C++ 2015-2022 Redistributable (x64)**。

## 许可证

MIT，详见 [LICENSE](LICENSE)。



