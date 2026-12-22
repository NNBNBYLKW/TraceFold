# 品牌资产维护

TraceFold 品牌采用自有的 B「叠层资料卡」图形：三张错位资料卡及前卡上的两条索引线。图形不含第三方素材、字体或外部资源。

产品源位于 [`Assets/Brand`](../../apps/media-desktop/src/TraceFold.Media.Desktop/Assets/Brand/)：`tracefold-brand-b.svg` 为 32 单位网格、1024px 固有尺寸的母版；`tracefold-brand-b-optical-16.svg`、`-20.svg`、`-24.svg` 是对应尺寸的光学调整母版。16/20/24px 分别使用其专用 SVG，其余尺寸从主母版独立渲染。四份 SVG 是复现输入，工具不改写它们。

## 本地复现

从仓库根目录运行 [`render-brand-assets.cjs`](../../apps/media-desktop/tools/brand/render-brand-assets.cjs)。前置为已有 Node.js 和可解析的 Sharp **0.35.5**；字节一致性已在 librsvg **2.63.2**、libvips **8.18.7**、libpng **1.6.58**、zlib-ng **2.3.3** 的既有 Sharp 构建上验证，工具检查这五项版本。完整本地运行版本写入输出清单；其他操作系统或原生构建的字节一致性未验证。

下面的新输出叶须不存在，父目录 `.cache` 须已存在：

```sh
node apps/media-desktop/tools/brand/render-brand-assets.cjs --output .cache/brand-assets-run-01
```

如果 Sharp 不在 Node 模块查找路径中，可显式传入本机**已有**模块路径：

```sh
node apps/media-desktop/tools/brand/render-brand-assets.cjs --output .cache/brand-assets-run-02 --sharp-module /path/to/existing/sharp
```

示例模块路径需替换为实际安装位置；Windows 使用对应本地路径。工具不会安装、下载或自动获取依赖。依赖缺失、版本不匹配或 SVG 输入不符合受支持结构时，停止并报告。不要为复现自动安装未知依赖。

`--source` 可指定另一个已有目录，须含同名四份 SVG；省略时相对脚本定位产品源，不依赖当前工作目录。`--output` 必填且须为全新目录，父目录须存在；输出与源目录必须互不包含。未知/重复参数、路径穿越、链接及祖先重解析点均拒绝；Windows 另拒 UNC、设备路径、流路径和含糊路径名。Windows 通过系统自带 PowerShell 无窗口读取重解析属性，无法检查时停止。所有写入均限定新建且仍由本次调用持有的输出叶，文件使用排他创建；失败时保留部分输出供检查，不删除或覆盖目录。再次运行需另选新叶。

输出包含四份字节不变的 SVG 副本、16/20/24/32/40/48/64/128/256/512/1024px 共 11 张透明 RGBA PNG，以及含前九种尺寸的 ICO。ICO 使用独立 PNG 帧；256px 的目录宽高字节为零。工具使用单并发、关闭 Sharp 缓存，并检查 PNG 尺寸/透明通道、ICO 目录/偏移/帧解码和输出读回；`render-manifest.json` 记录参数、版本、源及输出 SHA-256。`--help`、`--version` 仅显示信息。

## 接入及显示状态

Brand 资产已由 WinUI 默认资源管道消费；产品项目同时通过 `ApplicationIcon` 将该 ICO 配置为可执行文件图标，`MainWindow` 在初始化时调用 `AppWindow.SetIcon` 设置运行时窗口图标，并从输出目录解析同一 ICO。普通桌面启动在 launch options 验证后、`AppInstance`/UI 前设置进程级显式 AppUserModelID `TraceFold.Media.Desktop`；setter 非零 HRESULT 或异常只写安全 `stderr` 回执，不阻断启动。该 process identity 是待验证的 taskbar identity 候选，实际进程 AUMID、glommed 状态、图标缓存、视觉及 Close 行为仍为 `Unknown`；源代码与本地渲染不证明通用 taskbar 图标已修复或 AUMID 必需。

默认青绿为 `#0F766E`；深色与高对比应用应按实际主题映射 SVG 根 `color`，外部图片不会自动继承宿主颜色。渲染与字节一致性检查不构成真实系统主题、任务栏、快捷方式或图标可辨认性验收。
