# TraceFold ReaderProbe

独立、unpackaged WinUI/WebView2 离线阅读实验工程。它不引用 Desktop/Application/Infrastructure，不接产品 Host、书架、用户 DB、空间 catalog 或原件写入。源码包含 locator-feedback 与 Node mock 判别；真实 WebView2/PDF.js/Readium 前台运行、P1 选型与产品阅读功能完成仍须单独验证。

## 初始化中关闭

窗口 `Closed` 先使该实例的初始化寿命失效，再关闭 WebView2 和保留流。
`CreateWithOptionsAsync` 返回后先复核寿命，不打开已关闭窗口的 WebView2；
`EnsureCoreWebView2Async` 返回后，设置、事件注册、状态更新和 `Navigate` 只能经
`WindowInitializationLifetime.TryPublish` 发布。因此关闭发生在任一初始化 await
期间时，晚到 continuation 不会继续访问已关闭的 XAML 树。

这里依赖的是 WinUI 同一 UI 调度线程上 `Closed` 与 await continuation 的串行关系；
`TryPublish` 不是通用跨线程原子锁，也不扩展为对全部浏览器事件的治理。

该防线只覆盖本工具窗口的初始化期竞态，不是历史 `0xC0000409` 的根因结论，也不
把 ReaderProbe 的 PDF/EPUB 能力写成正式库已支持。当前受管 `MediaKind` 为
Image/Video/Comic/Audio/Software/EBook；正式库目前只提供 Windows 原生
`Windows.Data.Pdf` 的活动 PDF 物理页阅读。正式库 EPUB 另有受控
package/container/OPF/spine 准入和一个纯文字章节阅读入口；该入口不执行脚本或
样式，不渲染资源，也没有 Readium 富布局。ReaderProbe 的 PDF.js 文本查找/校对
预览和 Readium EPUB 导航仍是独立工具能力，不能替代正式库阅读。正式库 PDF 物理页
和可读 EPUB spine 章的自动阅读进度由当前空间 SQLite 保存，并与 ReaderProbe 的
样本、存储和恢复状态分离。定向判别位于
`apps/media-desktop/tests/TraceFold.Media.ReaderProbe.Tests/`。

```text
dotnet test apps/media-desktop/tests/TraceFold.Media.ReaderProbe.Tests/TraceFold.Media.ReaderProbe.Tests.csproj -c Release
```

该测试不启动 WinUI、WebView2、PDF.js 或 Readium。它验证 open/close 纯状态、关闭与
延迟 continuation 的竞争形状，并拒绝缺少两道窗口寿命复核的旧实现形状。

## Locator 操作状态

`Capture locator` 成功后，页面独立显示捕获样本、内容版本及 PDF 页或 EPUB
href/锚点/position，不清除为后续 frame 状态让路。独立结果区承载 Open、Capture、
Dispose、Restore、Dispose/reopen 和失败状态；其中恢复结果同时给出目标与实际
locator：

- 尚未捕获时明确提示先导航并点击 `Capture locator`，不会把空捕获误报为跨样本
  版本冲突，也不会销毁当前读窗。
- 捕获属于其他样本或版本时严格拒绝，并注明保留当前读窗。
- 只有本次 reopen 返回的 locator 与捕获目标相符，才显示 Passed 及 expected/actual；
  frameLoaded、`positions=<总数>` 或异步导航事件不能替代该结果。

## EPUB 目录目标确认

EPUB 目录项以实际 href、fragment 和当前 Readium frame 为准，不以
`currentLocator.position/progression` 与目录目标全等为成功条件。短章可能一次显示
多个段落，`go()` 已接受后 `currentLocator` 仍可能是本章首个 locator（例如
`p001`），而被点击的 `#p003` 已在同一屏可见；该组合是有效目标，不是点错。

确认顺序为：当前 `navigator.pool._frameFor(href)` 返回的同一 frame 对象仍在
`currentFrames`；其 iframe 仍在 ReaderProbe reading surface 中且没有被
`display:none`、`visibility:hidden` 或零透明度隐藏；`getClientRects()` 至少有一个
实际片段与 reading viewport 正面积相交；有 fragment 时还必须在同一 iframe 的文档中
找到对应锚点，并逐片段确认实际可见交集。多列/分段 geometry 不能只用包围盒判断。

- 没有新的 viewport event 不构成失败；首次 frame 仍在校准时，只按原 observation
  deadline 使用可取消 `requestAnimationFrame` 重测，不增加固定 sleep。
- 导航 callback 未接受时，即使先前短暂看到目标也返回 `Rejected`，不会在 accepted
  后复用旧几何；接受时会重新读取当前活动 frame。
- 非活动 frame、脱离 surface、隐藏或离屏 frame/anchor、缺锚点分别保留为可读状态；
  陈旧回调不能覆盖后续导航。结果区会明确显示请求的 `href#fragment` 与“首个报告的
  locator”，不要求用户自行把章首 `p001` 解释成目标 `p003`。

定向 Node 判别覆盖短章无 viewport event、旧 locator 等值形状、accepted 前观测、
隐藏/非活动/脱离/离屏对象、分段 rect、缺锚点、拒绝请求和迟到回调。真实 WebView2
点击与视觉仍由前台验收确认；该能力不外推到正式库 EPUB 支持或 PDF。

## EPUB 阅读配色

ReaderProbe 的 EPUB 阅读设置提供 `White`、`Paper`、`Dark` 三套配色，并通过正式
Readium `EpubPreferences.backgroundColor` / `textColor` 应用：

- White：`#FFFFFF` / `#121212`
- Paper：`#F4ECD8` / `#2B241B`
- Dark：`#171A1B` / `#F2F4F5`

字号、滚动布局和配色在同一次 `submitPreferences` 中合并，修改字号或布局不得丢弃
已选配色。实现不请求 `invertFilter` 或 `darkenFilter`，因此正文配色变化不应把合成
图片反相或变暗。真实 Readium 视觉与鼠标操作由隔离 ReaderProbe 前台验收确认；本项
不启用正式库 EPUB，也不改系统主题。

## 命名书签

ReaderProbe 的命名书签按 fixture `id` 与完整 SHA-256 版本过滤，存放在当前 Run
隔离 WebView2 profile 的 `localStorage`。同一 Run 中关闭 reader、刷新页面或重新打开
同一 fixture 后可继续看到该书签；新 Run、正式库和跨 Run 书签未交付。

选中书签后可原地改名。改名只更新同一 `id` 的 `name`，保留 locator、
locator summary、创建时间、在列表中的位置及 fixture 内容版本；空白、重复名、
旧列表或错 fixture/版本的操作被拒绝，存储写入失败时保留原值。切换选择或清空
输入不会写入；只有点击“Rename selected bookmark”才提交。

“Bookmark current first reported locator”只保存点击时 `reader.locator()` 返回的当前
首个报告位置，不保存最后一次目录点击请求。短章中即使 `#p003` 已被独立确认可见，
只要 current locator 仍是 `#p001`，书签就明确保存 `p001`，不会把目录请求冒充为
current locator。恢复后 PDF 以实际渲染页的可见几何确认；EPUB 有精确 fragment 时以
同一活动代次的 frame、锚点和 viewport 可见证据确认，不能只用 `go()` 成功或
currentLocator 相等自证。不匹配、陈旧选择或换书后的迟到结果按失败处理。

定向 Node 回归使用可控 `localStorage` 替身覆盖：同书版本过滤、不同书/版本同名隔离、
同 profile 重读、重复名称拒绝、跨书陈旧删除拒绝、非法/超限 locator、损坏存储、写入
失败保留旧值及 UI/`reader.locator()` 接线。真实 WebView2 左侧书签列表、关闭/重开和
恢复视觉需要前台验收。

## 选区到定位对照

`tests/selection-locator-comparison.test.mjs` 读取实际冻结 v1 的 `pdf-text` 与
`epub-horizontal` catalog/字节哈希，再以合成 DOM/Readium adapter 执行实际
`web/pdf.js` 与 `web/epub.js` 的选区回调：

- PDF 选区事件必须携带当前 `pageIndex0/pageNumber1/zoom/rotation`，并把可视区
  选区矩形归一化到当前页。
- EPUB 选区事件优先使用 `textSelected.locator`。冻结 Readium 的真实
  BasicTextSelection locator 最少只有 href；fragment、position、progression
  只有实际存在时才比较，不能把 current locator 的额外字段写成选文已恢复。
- 只有引擎未提供 selection locator 时才回退到当前 locator，界面必须标明
  `currentLocator.fallback` 来源及其实际 capability。
- `positions=16` 是可定位位置总数，不得冒充选中位置。
- 每次 Open 都绑定独立 reader 代次和来源 fixture；关闭或重开后，旧 reader 的迟到
  selection 回调不得覆盖当前选文。

前台步骤：`Open real engine` → 在 PDF 文本层或 EPUB frame 中选中指定合成文字
→ 核 `Selection` 行显示选中文本及 PDF 页或 EPUB href（以及实际存在的可选位置字段）→
用 Previous/Next 离开该位置 → 单击 `Restore selection locator`。结果区会显示
expected/actual 和 locator source/capability；它只恢复可证明的选择位置，不会声称
恢复精确高亮、段落或文本选区。

运行命令：

```text
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/selection-locator-comparison.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/selection-restore-visible.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/noninitial-locator-recovery.test.mjs
```

该测试只证明引擎模块与桥消息的定位语义。若 P3C 依赖选区导航，进入真实 WebView
验收前至少还须由实际 PDF text layer / Readium `textSelected` 产生选区事件，并把
该事件携带的 locator 送入同一 expected/actual 与重开校验；不能用位置恢复结果替代
选区，也不能用总数或章标题替代选中 locator。

## PDF 逐页文本提取

独立入口 `PdfTextExtract.mjs` 使用现有本地 PDF.js `6.4.299` legacy Node build，
由调用者显式选择一个绝对 PDF 路径；它不枚举目录、不下载字体/模型、不执行 OCR，
也不接入产品 Host 或正式文件库。输出逐页保存：

- 稳定 `pageIndex0` / `pageNumber1`，`pageLabel` 仅作显示且明确标记重复；
- `ExtractableText` / `NoExtractableText`，与 ReaderProbe 文本层使用同一判断含义；
- 保留 PDF.js 文本项顺序与 `hasEOL` 换行的文本，以及该页 UTF-8 文本的 SHA-256
  `contentId`；
- 输入 PDF 字节数和 SHA-256、PDF.js 版本，以及每页 locator。

“无文本”只表示该 PDF 没有可提取文本层，不代表已做 OCR，也不代表扫描件识别失败。

```text
node apps/media-desktop/tools/TraceFold.Media.ReaderProbe/PdfTextExtract.mjs \
  --pdf <absolute-input.pdf> --output <absolute-new-output.json>
```

`--output` 可选；省略时 JSON 写 stdout。写入使用同目录唯一暂存文件和无覆盖发布，
因此并发创建同一目标时也只有先发布者保留完整字节；输出路径已存在时拒绝覆盖。
解析失败或逐页提取失败时以非零退出且不创建输出文件。`--pdfjs-root` 仅供另一份完整、同版本的
本地 `pdfjs-dist` 目录使用。该入口是 ReaderProbe 的 PDF.js 文本能力，不宣称
正式库 PDF 使用相同引擎、不提供 OCR，也不证明 EPUB 正式阅读已完成。

## PDF 文本查找与物理页定位

ReaderProbe 的同一 PDF 窗口提供有界文本层查找。打开文本型 PDF 后，在
`PDF text search` 输入 1–128 个字符并单击 `Search PDF text`；每个结果显示
`pageNumber1` 和 `pageIndex0`、匹配次数及有界原文片段。单击结果会用
`pageIndex0` 直接打开该物理页，并核当前渲染文本层仍包含查询文本。

- `pageLabel` 只显示、不参与定位；重复标签会明确显示重复页数。
- `NoExtractableText` 页仍计入总页数并单列为“无可提取文本层”；查找不会尝试
  OCR，也不会把图像页说成搜索失败。
- 每次 Open 创建独立索引和代次；关闭、重开或换样本后旧结果不能打开。
- 索引最多 500 页、8 MiB 提取文本；查找和页面渲染仍受现有 30 秒操作边界约束。

先按后文“Runner 分阶段执行”中的样本生成步骤准备 `.cache/reader-p1/fixtures/v1`，再从仓库根以该绝对目录为参数运行离线判别入口。它使用真实本地 PDF.js 读取合成文本样本，并绑定生产 `PdfReader.searchText`、物理页导航、文本层内容核验与结果按钮：

```powershell
$fixtureDirectory = (Resolve-Path '.cache/reader-p1/fixtures/v1').Path
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-search.test.mjs $fixtureDirectory
```

该测试查询第三页唯一短语，断言物理页为 `pageIndex0=2/pageNumber1=3`，且重复显示
标签 `1` 仍被标记为重复；另核纯图 PDF 的可提取文本页为零。真实 WebView2 点击与
画布/文本层视觉仍由前台验收确认。

## PDF 逐页人工校对

`PdfTextProofread.mjs` 复用 `PdfTextExtract.mjs` 已产出的逐页文本身份。正常流程先为
一个物理页生成可编辑修订单，自动绑定 PDF 字节/SHA-256、提取件字节/SHA-256、物理页码、
原文本摘要和原文本；调用者只改 `pages[0].text`，再把同一文件交给 apply 模式。输入 PDF、
提取 JSON 和修订单均不被修改，模板和结果目标都必须是不存在的新文件。

创建修订单：

```text
node apps/media-desktop/tools/TraceFold.Media.ReaderProbe/PdfTextProofread.mjs \
  --pdf <absolute-input.pdf> \
  --extraction <absolute-extracted-text.json> \
  --page-number <physical-1-based-page> \
  --template <absolute-new-template.json>
```

只修改模板中的 `pages[0].text`，随后应用：

```text
node apps/media-desktop/tools/TraceFold.Media.ReaderProbe/PdfTextProofread.mjs \
  --pdf <absolute-input.pdf> \
  --extraction <absolute-extracted-text.json> \
  --corrections <absolute-edited-template.json> \
  --output <absolute-new-proofread.json>
```

apply 模式仍接受同 schema 的显式 corrections；每项必须绑定 PDF 与提取文件身份，以
`pageNumber1` 选择物理页，并提供该页原 `textSha256` 作为旧摘要门。模板模式的
`--template` 已存在时拒绝覆盖，也不与 apply 模式参数混用。输出按
`pageIndex0/pageNumber1` 保序保存全部页，校正页另带原/新摘要、原/新字节数和有界预览，
输出来源同时记录 PDF、提取件和 corrections 的字节/SHA-256。

- 目标页必须是 `ExtractableText`；纯图页不会被写入 OCR 文本。
- 模板模式会自动拒绝不属于所选 PDF 的提取件，不要求调用者手算或填写摘要。
- 错误 PDF/提取件身份、陈旧页摘要、不存在/重复的物理页、含 NUL 或超限文本均拒绝。
- 模板或输出已存在时拒绝覆盖；失败不发布部分结果。
- 运行前后复核 PDF 摘要；调用者也可据输出中的物理页记录直接重定位。

定向真实回归使用冻结的三页文本 PDF 与纯图 PDF：

```text
node --experimental-vm-modules \
  apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-proofread.test.mjs \
  <absolute-fixture-directory> <absolute-new-work-directory>
```

该测试真实提取后先为物理第 3 页生成模板，核模板自动绑定来源、原摘要和原文本，再只
替换模板文本并 apply；断言重复页标签 `1` 下第 2 页不变、第 3 页按 `pageIndex0=2`
重定位；并核模板/结果复用输出、错误源、旧摘要、错误页与图像页保守拒绝。这是本地离线
工具交付，不是正式库 PDF/OCR 支持。

## PDF 文本校对可视入口

`PdfTextProofreadUiServer.mjs` 在这份 CLI 之上提供本机浏览器校对入口。它只绑定
`127.0.0.1`，并要求页面显式选择 PDF；提取 JSON 可省略。后续可再选择同一来源导出的
旧校对结果。变更和导出请求还须通过本机 Host、同源 Origin/`Sec-Fetch-Site` 校验。
服务不访问外部网络，不启动 OCR，也不写正式产品库。

```text
node apps/media-desktop/tools/TraceFold.Media.ReaderProbe/PdfTextProofreadUiServer.mjs \
  --samples <fixture-directory> --results <new-or-owned-results-directory> --open
```

无浏览器的包级预检：

```text
node apps/media-desktop/tools/TraceFold.Media.ReaderProbe/PdfTextProofreadUiServer.mjs \
  --verify-only --samples <fixture-directory> --results <new-results-directory>
```

本机无窗回归：

```text
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-proofread-copy.test.mjs
node --no-warnings apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-proofread-modified-pages.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/proofread-zoom.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-proofread-ui-dom.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-proofread-ui-zoom.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.ReaderProbe/tests/pdf-text-proofread-ui.test.mjs \
  <fixture-directory> <absolute-new-work-directory>
```

“恢复本页原文”的无窗 DOM 回归覆盖确认取消、多行草稿恢复及一次性撤销、继续编辑或
换页后撤销失效、纯图页禁用和另一物理页草稿保持；恢复与撤销都不触发导出、文件或剪贴板写入。

页面按 `pageIndex0/pageNumber1` 呈现物理页，页标签只显示且可重复。用户选择的 PDF 和
提取件会复制到本次结果目录下的会话，原件不修改；导出使用现有
`tracefold.pdf-text-proofread.result` 契约并写入新的校对 JSON，不覆盖提取件。程序：

- 只选择 PDF 时，用户单击“载入并核验来源”后，服务才从本次 `source.pdf` 会话副本调用
  同一 `PdfTextExtract.mjs`/固定 legacy PDF.js 读取文本层，并把精确序列化结果保存为
  会话中的 `extraction.json`。并发请求共享一次提取；失败或来源在提取期间变化时不发布
  部分提取文件。页面提供该生成文件的下载入口，后续新会话再次只选同一 PDF 时可得到
  同一提取字节身份并导入旧校对结果。
- 显式提供已有提取 JSON 时仍按该文件原始字节计算并核对 SHA-256，不使用页面重建内容
  替代原文件身份。纯图 PDF 生成零可文本页的合法提取结果，页面明确显示“无文本层”且
  不启动 OCR。
- 拒绝错配 PDF/提取件、非连续页、旧来源和纯图页 OCR。
- 文件选择区内分别显示“正在校对”和“待载入”，并独立用一句说明切换时机。选择新的
  PDF 或提取 JSON 只形成待载入候选，不会立即清空当前会话、页面或草稿；文件选择框的
  值不会被程序赋成绝对路径。普通点击“载入并核验来源”若只是同一个 `File` 对象则保持
  现会话。
- 切换前会先保存当前页并读取草稿快照。存在校对内容时，确认文案只说明当前会话页数
  与“切换将关闭当前会话”，不会声称每页都从未导出。取消后当前来源继续可编辑、导出、
  复制和续旧稿。
- 新 `File` 对象即使同名、同长度、同修改时间也必须上传核验，不能只凭浏览器元数据
  判为同一来源。服务端 PDF 与提取 SHA 都等于当前会话时保留现会话和草稿；任一身份
  变化才继续切换。
- 新来源完成 PDF/提取身份核验、打开 PDF 文档并成功渲染、取回首个物理页文本后，才
  原子替换当前会话。首个物理页失败的候选会被丢弃，旧会话和草稿仍保持可导出/复制。
  等待期间若继续编辑、改选来源，或当前导出/导入/复制仍在途，候选不会覆盖当前状态。
- 一次载入会话的 PDF/提取件字节各计算一次 SHA-256；页面投影和导出复用缓存的
  `pdfSha256` / `extractionSha256`，不对同一大文件按每个请求重复整读重算。
- 在每次选文件、切物理页和导出时复核代次；旧页面或旧文件的迟到失败、渲染和导出结果
  不能清除新会话，也不能把旧页文字按新页提交。
- 原页预览提供 100%、150%、200% 三档倍率；100% 保持既有外观，底层 PDF.js viewport
  以 `1.2` 为基准，150%/200% 分别按 `1.8`/`2.4` 重绘，不以 CSS 放大伪装。画布在窄
  视口超宽时从 inline-start 排布以便左右滚动，宽视口有余时居中，CSS 不把画布缩回。
- 缩放只替换当前物理页画布；当前编辑文字、光标位置、来源、草稿、页号、查找结果和
  导出状态不重置。手动缩放失败在分配新画布前拒绝并保留上次成功图；倍率选择回落到
  上次成功值。翻页或待载入首屏遇到高倍率预算失败时自动尝试 100%；100% 仍失败时
  页码保持可操作，可切回其他可读页并恢复原页草稿。
- 单页画布预算为任一边不超过 8,192 像素、总像素不超过 32,000,000。活动页重绘和
  候选首屏各自持有渲染取消所有者：候选首屏更新不会取消当前页的翻页/缩放渲染；来源
  提交、切页或新缩放只取消各自所属的旧任务。
- 未导出的编辑按会话与物理页暂存，切到另一页再回来不会无声丢失；不同 PDF 的相同页码
  相互隔离。纯图页不会生成草稿；文字改回提取原文会移除该页草稿。
- 可提取文字页提供“恢复本页原文”：操作前明确确认，只替换当前会话中的当前物理页，
  不更新任何已导出结果、文件或其它页；原草稿即使被主动删空或包含多行也会保留为一次性
  “撤销本次恢复”的输入。继续编辑、换页、换来源、重新载入或旧稿导入后撤销失效；
  纯图页、无差异页、来源未就绪和独占加载期间动作禁用。恢复或撤销会复用既有草稿、
  已修改页、查找和离页保护状态，且不改变纯图页或重复页标签的物理页身份。
- 页面提供按物理顺序排列的“已修改页”选择器和“回到该页”按钮。列表只投影草稿存储
  中仍有实际差异的物理页，显示物理页号、可重复页标签和真实总数；纯图页不进入列表。
  空原文页有非空修订、或原有文字被主动删空时都仍属于修改页，改回提取原文才移除。
  同一已修改页连续输入只更新该页成员状态，不重建现有选项或抢夺输入焦点；新增、移除
  或同页更新不会扫描整份原文。单击“回到该页”复用正常物理页打开、渲染、草稿恢复和
  身份门，同一当前页不重复清空重绘。换源失败/取消保留现列表，只有成功提交新来源才
  清空；普通翻页、后发点击、导入门或目标被撤销会使旧跳转失效，迟到结果不能覆盖
  后发页面或显示成功。导出结果不会清除草稿或修改页列表。
- “导入旧校对稿”先用当前 PDF、提取件和缓存身份核对旧结果的完整物理页集、页摘要、
  修订记录及重新计算结果。只有整份结果一致后才替换草稿；已有校对内容时必须明确
  确认，取消或核对失败均保留当前草稿。确认文案只陈述当前会话页数，不推断这些页是否
  已导出。与提取原文相同的合法修订记录被接受，但不会生成草稿。没有原 corrections
  文件时，入口不会宣称已核验该历史文件自身的 SHA。
- 来源已经载入后再次点“载入并核验来源”不会清空当前会话；同一 `File` 对象的重复
  载入为 no-op，新对象按服务端字节身份核对。续编旧稿仍使用同一“导入旧校对稿”入口。
  导入提交后若当前页刷新失败，提示会区分为“草稿已导入并保留、页面显示刷新失败”，
  不会改写成未导入。
- “在当前校正文稿中查找”使用各物理页当前的校正文稿（包括未导出草稿），按 Unicode
  不区分大小写做逐页字面量匹配，不跨页拼接，也不会把纯图页当作 OCR 文本。结果显示
  物理页号；重复页标签不参与页身份。命中超过 100 条时，摘要分别显示已列出的条数和
  完整命中总数。点击或键盘激活结果后，在“校正文稿”textarea 中选中该命中确切的
  UTF-16 区间并让其可继续编辑；同一已加载页不重读、不重绘，只有跨物理页时才走既有
  页面切换门。匹配坐标与 textarea 的 LF 行尾一致，但不会改写提取 JSON、导出或证据的
  原始字节；emoji 使用 UTF-16 code unit 且拒绝把选区落在代理对中间。编辑正文、改变
  查询或更换来源后，旧命中立即失效；session、物理页、正文修订、查询或被匹配原文任一
  不一致时，迟到/旧结果按钮都不能改光标或导航。这里选中的是校正文稿区间，不是 PDF
  图像坐标，也不宣称恢复高亮或精确段落。
- 每个命中另提供显式的“在原页定位”。未修改页沿用全页精确映射；修改页只有在命中
  完整落于唯一的非空单行，且该整行经 LF 规整后在当前草稿与原始提取文本中逐 UTF-16
  code unit 相同并各出现一次时，才按行内偏移映射回原文，称为“对应原文唯一整行”。
  同一直线上多个相同片段按用户实际选择的命中所在偏移处理；跨行、重复整行、行文本
  不同或无法确认编辑历史时明确提示且不高亮。继续使用 6.4.299 导出的真实
  `TextLayer`、与 canvas 相同的 viewport、CSS 像素与 DPR 分工及页面级
  `--font-height`、`--scale-x`、`--rotate`、`--min-font-size` 样式，再由精确 UTF-16
  Range 的页内 `getClientRects()` 绘制高亮。重复词和跨文本项按物理页坐标映射；换倍率
  以新 viewport 重验并重绘，切页、换源、改查询或改草稿会清除旧高亮。纯图页、文本层
  不一致、节点或有效页内矩形不可确认时明确提示且不高亮。
- “一次另存全部已修改物理页”先验证提交中的页身份、重复项、可提取状态与文本限额，
  再过滤仍等于原文的页，最后按同一 `tracefold.pdf-text-proofread.result` 契约写出
  一个新结果。单页和批量导出共用 64 MiB 成品上限；超限在创建结果文件前拒绝。
- “复制整份已校对文本”复用跨页查找的同一身份绑定逐页语料，并按物理页顺序覆盖当前
  未导出编辑与已导入旧稿。主动删空的文字页不会回退到提取原文，重复页标签不进入正文，
  纯图页不产生文字；非空页之间以一个空行分隔。载入或刷新来源时页面会预取并缓存该
  会话的逐页语料；准备期间复制按钮禁用并显示状态，准备失败可由按钮再次触发重试。
  语料就绪后，用户点击会在任何网络 await 之前用最新草稿同步合成并立即调用标准
  `navigator.clipboard.writeText`。页面不读取剪贴板、不查询额外权限，也不提供后台复制。
  无文本、浏览器不支持或写入被拒绝时如实显示，保留当前草稿；失败路径不写入别的内容。
- 结果目录只有在正常会话或显式导出时才产生新文件；服务关闭后不后台处理。

## 离页与关闭保护

- 校对页只在当前草稿与一个可重开的完整结果快照不一致时注册标准浏览器
  `beforeunload` 提示；没有丢稿风险时不注册，避免无意义地影响页面生命周期。
  浏览器有权不显示提示，本入口不能假定该提示必然出现。
- 批量“另存全部已修改物理页”成功写入的新结果，或完整“导入旧校对稿”成功后的
  草稿集合，可以作为当前会话的完整恢复基线。两个单页结果不会被合并成一份虚拟
  整稿快照；单页导出只更新该页的回退参考，不会清除仍有效的整稿差异状态，且只有
  它是当前唯一修改页时才足以覆盖当前会话。
- 只有整份当前稿都等于原始输入时，才以原 PDF/提取件作为完整恢复基线。仅把快照
  中部分页改回原文、同时保留另一页快照内容会形成混合状态，不属于某一整稿文件，
  仍要求整稿导出或导入后才能解除保护。
- 点击“关闭本地入口”时，有未覆盖草稿会先要求明确确认；取消发送零请求。请求成功
  必须收到 `{"status":"stopping"}`；失败、非预期响应或网络错误会恢复编辑控件，并
  保留当前页面和草稿。
- 确认关闭并收到有效停止应答后，页面显示“本地入口已接受停止请求，可以关闭此页面”，
  同时移除本次离页提示。`pagehide` 仅在页面真正离开且不是 bfcache 保留时释放当前
  PDF 文档；`persisted` 页面不执行清理，取消导航也不改变会话。

真实浏览器文件选择、页面视觉与键盘操作归前台验收。该入口仍是 ReaderProbe 的隔离
PDF.js/Readium 工具能力；正式库 PDF 使用独立的 Windows 原生阅读纵切，两者不能
互相替代或共享未验证的持久位置。

## 依赖与入口

工程沿用 `net10.0-windows10.0.26100.0`、WindowsAppSDK `2.3.1`，本工程局部 `VersionOverride` 固定 WebView2 SDK `1.0.3719.77`。不改 solution、central props 或 SDK。Evergreen Runtime 由机器现有安装提供；本工程不下载、安装或更新 Runtime。注册信息与实际初始化/兼容性是不同证据。

PDF.js `6.4.299` 的 core、worker、全部包内 CMaps、standard fonts、wasm、ICC 资源均来自固定 registry 包。Readium navigator `2.14.0` / shared `2.8.0` 按实际发布包 API 调用 `HttpFetcher → Manifest.deserialize → Publication → positionsFromManifest → EpubNavigator.load()`。包内 `dist` 是 ESM，含已生成的 DOM 模块、CSS 字符串和内部相对模块；显式 import map 解析 bare imports，不使用 CDN、Node server 或假 navigator。`web/readium-entry.js` 只重导出真实包；不需要新增 bundler。完整 pin、registry integrity、字节数和 SHA-256 在 [assets.lock.json](assets.lock.json)。许可范围见 [THIRD-PARTY.md](THIRD-PARTY.md)。

I2 的可视入口使用 PDF.js 现代 `build/pdf.mjs` 与 `build/pdf.worker.mjs`；既有
`PdfTextExtract.mjs` 的 Node 路径实际使用 `legacy/build/pdf.mjs` 与
`legacy/build/pdf.worker.mjs`。因此 I2 人工包只保留这两个 legacy 运行文件，
不复制 entry/CLI 未引用的 legacy source map、sandbox、image decoder 或 web 构建物；
现代 build、CMaps、standard fonts、wasm、ICC 与根/分项许可仍完整保留。

发布的 `css-selector-generator/esm/utilities.js` 有一个省略 `.js` 的相对 import；资源表为 `esm/utilities-dom` 显式登记到同一原始 `utilities-dom.js` 字节。它不是任意扩展名/磁盘 fallback，不改第三方文件。

普通 ReaderProbe 启动：

```text
TraceFold.Media.ReaderProbe.exe --workspace <TraceFold root> --run-id <new-id>
```

无 GUI 的静态资产包布局预检：

```text
TraceFold.Media.ReaderProbe.exe --verify-static-assets --workspace <TraceFold root> --run-id <new-id>
```

`--run-id` 仅字母、数字、连字符，最长 64；run/evidence 叶必须不存在。路径固定由 workspace 派生：

| 用途 | 路径 |
| --- | --- |
| 官方包/原 tarball | `.cache/reader-p1/packages/`、`.cache/reader-p1/upstream/` |
| 显式静态资源映射 | `.cache/reader-p1/assets.files.json` |
| 只读合成样本 | `.cache/reader-p1/fixtures/v1/`，六项基础样本加 `nested.epub`（当前共七项）及 `fixtures.json` |
| WebView2 profile | `.cache/reader-p1/runs/<run-id>/profile/` |
| 运行证据 | `artifacts/evidence/reader-p1/<run-id>/` |

包级预检必须从最终 `app` 目录中的真实产品可执行文件启动，不能把测试项目的
`AppContext.BaseDirectory` 当宿主布局。它会同时校验固定
`.cache/reader-p1/assets.files.json`（554 个 URL、553 个唯一文件）、全部
PDF.js/Readium 静态内容，以及 `/app/bookmarks.js`、PDF.js、EPUB.js、Readium
入口的可读性与 MIME。成功结果写入本次 evidence 叶的
`STATIC-ASSET-CHECK.json`，启动过程中不创建窗口。

仅官方静态包可重取/展开。profile、首败和运行报告保留，不由准备脚本删除。已有 `WEBVIEW2_*` 环境覆盖会在初始化前拒绝；实际 `UserDataFolder` 也必须匹配显式 owned profile。操作员不要给 XAML WebView2 添加 `Source` 或调用默认初始化，否则会破坏此顺序。

## Runner 分阶段执行

以下保留可重复执行命令。构建、样本生成与 GUI/前台操作由操作员按受控会话串行安排，不能与产品 GUI 并行。每阶段绑定实际 argv/cwd、源码磁盘 SHA、工具版本、输出、退出码和新持久证据叶；失败保留首件，不自动重试，不将普通编译错误称作权限或策略拒绝。若工具或权限明确拒绝，停止对应动作。

PowerShell 使用已验证的原生 PS7；`Prepare-Assets.ps1` 明确要求 PS 7.4+ / `System.Formats.Tar`，PS5.1 为 Unsupported，不修改现有双宿主工具。以下示例从仓库根执行；外层 TEMP/TMP 始终 scoped：

```powershell
$root = (Get-Location).Path
$tool = Join-Path $root 'apps/media-desktop/tools/TraceFold.Media.ReaderProbe'
$taskTemp = Join-Path $root '.cache/tmp/reader-runner-NEW-ID'
[IO.Directory]::CreateDirectory($taskTemp) | Out-Null
$previousTemp = $env:TEMP; $previousTmp = $env:TMP
try {
    $env:TEMP = $taskTemp; $env:TMP = $taskTemp
    # Execute exactly the scheduled phase below here.
} finally { $env:TEMP = $previousTemp; $env:TMP = $previousTmp }
```

1. **静态资产准备**（可重复；无 npm/install/lifecycle scripts）：

   ```powershell
   & (Join-Path $tool 'Prepare-Assets.ps1') -Workspace $root
   ```

   只读取锁定 registry tarball，核 SHA-256 和 SHA-512 SRI，再有界展开，拒绝链接/逃逸。每包压缩及展开各最多 80 MiB，压缩+展开合计最多 180 MiB。保存原包、元数据、LICENSE/NOTICE/COPYING 与 `assets-prepared.json`；不运行下载内容。完整离线缓存可直接用于此阶段，不需要联网。准备资产不启动引擎。

2. **样本生成**（已有有效 v1 时可复用，避免覆盖）：使用已有 Python 和 bundled `reportlab`、`pypdf`、Pillow，不安装依赖。依 PDF authoring 工作流，在首次生成命令前执行技能提供的 `mark_artifact_operation_started.mjs --operation-kind create --expected-output-count 3 --output-format pdf`（工具入口由 runner 从实际技能包定位，不假定仓库含该文件），然后在相同外层临时环境运行：

   ```powershell
   $python = (Get-Command python.exe -ErrorAction Stop).Source
   & $python (Join-Path $tool 'New-Fixtures.py') --workspace $root
   ```

   生成先写全新 `fixtures/attempts/<uuid>/`，成功才将确切 owned 目录 rename 为 `fixtures/v1/`；`generation.json` 记录生成器 SHA、三个 Python 库实际版本及样本规模。已有 v1 会拒绝覆盖；失败目录保留。生成不是渲染成功：runner 须用实际现有 PDF render 工具对小样本全页和较大样本代表页渲染/检视布局，保存 PNG/生成日志；工具缺失标 Unknown，不自动安装。PDF 用自有文字/图片，CJK CID 字体不嵌入 OS 字体。PDF.js 的 CMaps/标准字体走本地包，非嵌入 CJK 的实际系统字体回退要看真实截图。

3. **独立构建**：冻结本目录与静态资产/fixtures 的实际输入，使用现有 .NET 工具链。无新 SDK/Runtime 安装，不添加到主 solution。离线 restore 若缺包就保留失败并交回，不能用升级解决。

   ```powershell
   $project = Join-Path $tool 'TraceFold.Media.ReaderProbe.csproj'
   dotnet restore $project --source (Join-Path $root 'apps/media-desktop/.packages') --ignore-failed-sources -p:Platform=x64 -p:NuGetAudit=false
   # Only after a successful observed restore:
   dotnet build $project --no-restore -c Debug -p:Platform=x64 -o (Join-Path $root '.cache/reader-p1/build/NEW-CANDIDATE-ID')
   ```

   两命令分别记录；前一步不成功不运行后一步。build 日志不等同于测试通过；如安排现有测试执行器，按原约定保存 TRX。

   **手工验包布局**：打包时必须从同一次构建的完整
   `bin/x64/Release/net10.0-windows10.0.26100.0/win-x64` 复制整个 app，
   不能只使用 `dotnet publish --output` 目录。当前同一构建的完整 bin 为
   530 个文件、231,989,090 B，publish 输出为 527 个文件；两者路径差集是
   `App.xbf`、`MainWindow.xbf` 和 `TraceFold.Media.ReaderProbe.pri`。
   包根必须使用本目录的共享 `Verify-Package.ps1`，其从
   `PACKAGE-MANIFEST.json.appLayout` 核完整 app 计数/字节，并把
   `app/App.xbf`、`app/MainWindow.xbf` 和
   `app/TraceFold.Media.ReaderProbe.pri` 固定为三个唯一逻辑资源；同一路径重复、
   换成其它 XBF/PRI 或缺少任一项都拒绝。随后核 XBF/PRI 魔数、规定的 XAML/PRI
   类型标记及当次 manifest 的 SHA/长度。缺少 `appLayout` 或任一 WinUI 硬依赖
   都必须拒绝。

4. **前台启动**（需要受控桌面会话，且不能由上述 build 自动启动）：

   ```powershell
   & (Join-Path $root '.cache/reader-p1/build/NEW-CANDIDATE-ID/TraceFold.Media.ReaderProbe.exe') --workspace $root --run-id 'NEW-RUN-ID'
   ```

   以真实进程/启动时间/映像/窗口绑定；运行中不改受测源码/资产/fixtures。意外退出、进程失败或 30 秒观察超时停止该项并保留现场；不按进程名结束。正常关闭窗口后观察确切 owned 进程退出，保留 profile，不擅自清理残留。

## 前台动作与判定

初始只加载 shell，须点 **Open real engine** 才开所选样本。DOM 文本、PDF canvas 与 Readium iframe 都来自真实引擎，没有预渲染图片冒充。

| 样本/动作 | 应观察与保存的证据 |
| --- | --- |
| PDF text/CJK | 3 页真实 canvas 与文本层；鼠标选中英文/CJK；页 1/2/3 的 `pageIndex0` 为 0/1/2，`pageNumber1` 为 1/2/3，label 应为 `i`/`1`/`1`；label 不作主键 |
| PDF page / zoom | Go page、Previous/Next、75/100/150/200%；重渲染后仍可选区；选区报告为缩放无关的页内归一化矩形 + rotation + 有界文字，不是 OCR |
| PDF image-only | 图像实际显示；应记 `NoExtractableText`；不能据此断言真实扫描件、OCR 可用或选区通过 |
| EPUB horizontal | 真实 ZIP container → OPF → manifest/spine/nav/resources/positions → Readium；自有 PNG/CSS 本地请求；CJK 选区含真实 `textSelected` locator |
| EPUB vertical | `zh-Hans` + `rtl` 元数据触发发布版 CJK vertical 路线，CSS 为 `vertical-rl`；记录列方向/分页或滚动/选区截图，不仅检查 manifest |
| Capture / Restore / Dispose-reopen | 捕获 locator，先移到别处，再 Restore；再 Dispose/reopen at locator。报告同时留 expected/actual；布局下的近邻 progression 不自动算精确往返通过；跨 fixture/version 拒绝 |
| Larger samples | PDF 120 页；EPUB 20 章/1600 paragraph anchors。Sweep 仅 12 次串行实际 render/go；观察耗时、JS heap（若 API 提供）、请求条数/字节及 native host working set/private bytes，无速度/内存阈值或性能承诺 |
| Negative probes | 页面按钮尝试外域、错 token、另一书与原 token 拼接。外域可能先被 CSP 拒绝（不能算 host 拦截实证）；两个 book endpoint 应 403，并核 native 请求日志。拒绝 ZIP/XML/DRM 分支尚须单独授权的负向 fixture 回归，未以源码阅读补成通过 |
| Dispose / close | Dispose 释放 JS worker/frame；native ZIP 表的三个只读句柄按整个 probe 窗口生命周期保留，窗口 close 后观察它们释放及确切进程正常退出；profile 保留。`fixtures-before.json` 与 `fixtures-after.json` 字节/hash 应一致 |

报告 `events.jsonl` 保存三种窄 reader 消息 `ready/locator/selection`、引擎状态、资源状态、原生快照；`loaded-assets.json` 绑定实际加载资产。只记录自有样本文字。`EngineLoaded_VisualAndSelectionPending` 不是 Passed；资源 Timing 的 0 可能来自跨域隐私限制。JS memory 不等于整个 WebView 内存；native 快照不枚举/接管其他进程。断网完整性仍须在允许的隔离网络条件下实测，拦截日志不等于系统网络抓包。

## 边界与尚未验证项

- 有限 adapter 仅受控 EPUB 3、单 OPF、重排 XHTML/CSS/PNG、最多 64 spine/2048 entries/32 MiB 展开/每 entry 4 MiB/10000 positions。DTD/外部实体、dot segment/百分号/外部 href、脚本/事件/内联样式、未登记资源、加密/DRM/签名、非线性 spine、固定布局和其他媒体为拒绝/Unsupported。CSS 只接受生成器的两个精确自有样本字符串。它不是生产 EPUB sanitizer 或全规范实现。
- 每书随机 token + fixture SHA 定界，资源只从已登记 ZIP 流/自有 PDF bytes 读取。无磁盘路径 endpoint、原件写入、附件导出或内容脚本执行桥。GET/HEAD 与 PDF 单 Range 有界；响应保留最多 128 MiB 到 close（粗测应报告这个 PoC 自身开销）。
- trusted shell 与 book 请求使用不同 HTTPS 虚拟域；Readium 上游随后生成 **同 shell origin 的 blob iframe**，并依赖 `allow-same-origin allow-scripts` / 父窗口 DOM 接触。作者脚本在 adapter 拒绝；引擎注入脚本正常允许。不能把这说成任意不可信图书的跨源隔离已经验证。生产接入必须另审隔离架构。
- native 只订阅顶层 WebMessageReceived，校验固定 source、会话、fixture version、kind、64 KiB/depth16；消息仅作为惰性 report JSON，不执行文件、shell、数据库或其他 native 操作。
- 弹窗、下载、permission、顶层任意导航、非引擎 blob frame 导航、外部资源均关闭/拒绝；JS 保留给引擎。SDK/Runtime 初始化、worker/frame filter 实际覆盖、浏览器 import map、CJK 字形、竖排、选择与 locator 精度、负向/释放/性能仍须在受控环境中验证。

官方接口依据：[PDF.js release](https://github.com/mozilla/pdf.js/releases/tag/v6.4.299)、[Readium release commit HandlingPublications](https://github.com/readium/ts-toolkit/blob/03ce8bbf1229515eab0f55f3ed1d48e95895af76/navigator/docs/HandlingPublications.md)、[WinUI explicit WebView environment](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.webview2.ensurecorewebview2async)、[WebView2 Environment](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2environment)。最终实现还直接核对锁定 registry 包的 `types/src/epub/EpubNavigator.d.ts`、`HttpFetcher.d.ts`、`Publication.ts`、`Metadata.ts`、`FrameManager.ts`、`FrameBlobBuilder.js` 及真实 dist import 图，而非开发分支猜测。
