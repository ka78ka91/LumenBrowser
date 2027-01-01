# Lumen

一个基于 **.NET 10 + WPF + WebView2** 的轻量桌面浏览器。无边框自绘界面、多标签、暗色主题，不引入任何第三方 UI 库。

![预览](docs/preview-small.png)

## 特点

- **轻量**：发布后是**单个 2.4 MB 的 exe**（框架依赖 + ReadyToRun 预编译，启动更快），内核复用系统已装的 Edge WebView2，内存占用级别跟一个网页差不多
- **现代界面**：遵循 Lumen 设计语言（design/ 目录）：语义 token 双主题、72 枚矢量图标、40px 标题栏/44px 工具栏/胶囊地址栏；无边框窗口 + 自绘标签页/窗口按钮，平滑加载进度条
- **多标签**：新窗口链接自动开新标签、中键关闭、Ctrl+Tab 轮换、恢复已关闭的标签
- **暗色/亮色**：默认跟随系统，网页也会同步切换 `prefers-color-scheme`
- **新标签页**：本地内嵌页面，含时钟、搜索框、常用站点快捷入口（断网也能显示）
- **右键鼠标手势**：按住右键拖拽即可操作，带蓝色轨迹反馈；单击仍弹自绘右键菜单（复制/打开链接/翻译/源代码等）
- **网页翻译**：一键把页面可见文本译为中文（或把中文页译为英文），支持"显示原文"还原；翻译结果来自免费 MyMemory 接口
- **密码储存**：登录表单自动填充、提交后询问是否保存；密码用 Windows DPAPI 按当前用户加密，另有独立的密码管理窗口
- **关闭到托盘**：点关闭默认收到系统托盘（首次有气泡提示），托盘菜单可恢复或真正退出
- **细节**：HTTPS 锁标识、favicon、查找条、下载条、书签栏、页面内快捷键桥接、全屏视频、最大化贴合工作区、启动时 WebView2 环境与窗口并行初始化

## 运行

需要：Windows 10/11 + [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0) + Microsoft Edge WebView2 Runtime（Win10/11 一般已内置）。

```bash
# 直接跑发布版
publish\Lumen.exe

# 带网址启动
publish\Lumen.exe https://cn.bing.com
```

## 构建

```bash
dotnet build -c Release

# 单文件发布
dotnet publish -c Release -r win-x64 --self-contained false ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

想要免装运行时的版本，把 `--self-contained false` 改成 `true`（体积约 70 MB+）。

## 快捷键

| 快捷键 | 功能 | 快捷键 | 功能 |
| --- | --- | --- | --- |
| `Ctrl+T` | 新标签页 | `Ctrl+W` | 关闭标签页 |
| `Ctrl+Shift+T` | 恢复关闭的标签 | `Ctrl+Tab` | 切换标签 |
| `Ctrl+L` | 聚焦地址栏 | `Ctrl+D` | 收藏当前页 |
| `Ctrl+F` | 页面内查找 | `Ctrl+H` | 历史记录 |
| `Ctrl+R` / `F5` | 刷新 | `Ctrl+Shift+B` | 书签栏 |
| `Ctrl+±` / `Ctrl+0` | 缩放 / 重置 | `F12` | 开发者工具 |
| `Alt+←/→` | 后退 / 前进 | `Esc` | 退出全屏 / 关查找 |

### 右键手势

按住鼠标右键拖拽，松开后触发动作：

| 手势 | 动作 | 手势 | 动作 |
| --- | --- | --- | --- |
| ↓ 向下 或 →↓ 右再下 | 刷新页面 | ↑ 向上 | 回到页面顶部 |
| ← 向左 | 后退 | → 向右 | 前进 |
| ↓→ 下再右 | 新标签页 | ↓← 下再左 | 关闭当前标签 |
| ↑→ 上再右 | 下一个标签 | ↑← 上再左 | 上一个标签 |

不拖动、只是单击右键时，弹的是浏览器自绘菜单，菜单里也有手势速查入口。

## 代码结构

```
MainWindow.xaml        界面：标题栏、标签条、地址栏、书签栏、查找、下载条
MainWindow.xaml.cs     交互：标签生命周期、导航、下载、全屏、窗口消息
Models/BrowserTab.cs   单个标签页的状态（标题/URL/图标/加载态）
Services/ThemeManager  亮暗调色板，写入 Application 资源，DynamicResource 自动跟随
Services/BookmarkStore 书签持久化（%AppData%\Lumen\bookmarks.json）
Themes/Theme.xaml      控件模板：按钮、标签、菜单、滚动条、进度条
Assets/NewTab.html     内嵌的新标签页（postMessage 与宿主通信）
Services/BridgeScripts 注入网页的手势/密码/翻译桥接脚本
Services/TranslationService 免费翻译接口与文本分块
Services/PasswordStore  DPAPI 加密的密码保险箱
PasswordManagerWindow  密码管理窗口（查看/显示/删除/手动添加）
tests/test.html        本地功能测试页（翻译/自动填充/手势模拟）
```

## 实现要点

- **页面内快捷键**：WebView2 是子窗口，焦点在网页里时 WPF 收不到按键。因此在每个页面注入一段脚本，把浏览器级快捷键通过 `postMessage` 桥接回宿主（`MainWindow.KeyboardBridgeScript`）。
- **最大化贴合**：`WindowChrome` 无边框窗口最大化时会比工作区大出一圈，用 `WM_GETMINMAXINFO` + `SetWindowPos` 钳回显示器工作区。
- **多标签**：每个标签一个独立的 `WebView2` 实例，靠容器的可见性切换，保留各自的页面状态。
- **主题**：调色板切换时直接替换 `Application.Resources` 里的画刷，界面用 `DynamicResource` 引用，无需重载。
- **翻译**：提取可见文本节点 → 按 450 字符分块 → MyMemory 接口翻译 → 按索引回填，因此不破坏页面结构。免费接口有配额，单次上限约 4800 字符；网络失败时页面保持原文。
- **密码**：网页脚本只在表单提交时上报凭据，宿主弹条询问后才加密保存；填充时用 `CustomEvent` 注入输入框并派发 `input/change`，兼容大多数框架的监听。
- **诊断**：`%LocalAppData%\Lumen\crash.log` 记录未捕获异常；`LUMEN_THEME=dark|light` 可强制主题。
