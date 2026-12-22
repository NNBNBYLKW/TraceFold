# 漫画库与 CBZ 阅读器

当前桌面源码把 `MediaKind.Comic` 接入正式文件库的媒体筛选、卡片标签与选择摘要。漫画资产从 `LibraryPage` 的单选检查器展示真实显示顺序第一张作为封面，并单独显示已持久 `Progress.CurrentPageId` 对应的页位；单页续读消费同一条进度的规范化 `PageOffset`。连续滚动可以打开已有具名书签的 `PageId + PageOffset`；用户显式保存新书签时，也可记录当前实际主阅读页的图像页内位置。普通连续滚动和自动续读仍按页级保存，不因此产生非零阅读进度。检查器提供“开始阅读／继续阅读”和“打开漫画编辑器”两个独立入口。独立阅读与页序编辑都复用 `ComicEditorWindow` 宿主，CBZ 不进入图片或视频 `MediaPreviewControl`。

阅读器按当前选中空间取得 `IComicReadingServiceFactory`，每次从 `CreateAsync` 获得新的不可变服务与绑定。它不缓存可变的全局当前空间，也不接受用户直接输入的数据库或库根路径。读取入口为 `ComicReadingService.OpenAsync(assetId)`；当前页来自持久 `Progress.CurrentPageId`，否则取显示顺序第一页。单页阅读把同一条进度的 `PageOffset` 作为初始页内目标；连续滚动在用户显式打开具名书签时把书签的规范化页内位置交给同一导航。翻页本身仍只传递稳定 `PageId`，显示页码与 PageId 不混用。

页面由 `ComicReadSession.Pages.OpenPageAsync(PageId)` 按需提供只读、可定位的编码流。控制层完成图像解码后才释放页面流；失败不会自动跳到下一页，也不会记录成功进度。当前页重试固定已经发布的目标 `PageId`，在现有 reader 串行操作和同一 session/版本/Host 门内重新打开该页，不通过整卷重载回退到持久 progress 的旧页。晚到的旧选择 decode 结果在发布图像、页码、选择或 `Ready` 状态前重新核对 load generation 与当前性，过期时释放对应 session 且不写入进度。当前 CBZ 内只支持 PNG/JPEG。CBR、RAR、7z 和 EPUB 不属当前 CBZ 阅读能力。

`ComicReaderViewModel` 明确区分 `Preview`、`Reading` 与 `Editor`。`Preview` 的公开资料栏只保留封面、独立保存页位、开始/继续、编辑入口和必要状态/重试；页面翻页条、缩放、重复进度轨以及书签/核对控件均折叠，键盘与 UI Automation 不暴露这些预览工具，其内部旧浏览路径仍不写阅读进度。`Editor` 保留页序、书签、Undo/Redo 和映射核对的原有写义，但翻页与书签定位同样不推进阅读进度。`Reading` 从有效 `Progress.CurrentPageId`/`PageOffset` 续读；只有该窗口已经实际激活、当前不可变 `PageId` 对应的唯一页面 `Image` 实例满足真实视觉呈现回执，页内目标已经通过稳定滚动回执或用户明确手势结算，且 session/绑定/源版本/加载代次仍匹配时，才在同一 reader operation gate 和 `IUiWriteGate` 下提交进度。连续滚动的普通可见页仍只按页保存，默认 offset 为 `0`；仅用户显式打开已有非零书签时，实际恢复完成的该页位置才进入同一次呈现结算。连续布局显式保存书签时，控制层从当前主阅读页的实际图像内容矩形与真实 `ScrollViewer` 视口正交集计算规范化位置，并将该瞬时观测绑定到稳定 PageId、图像、会话和呈现代次；它只供本次书签保存，不替换普通连续滚动进度。真实短图若已呈现且没有页内滚动范围，可保存有据的 `0`；标题/留白、虚拟化未显示、滚动中、容器回收或代次失效时不得用默认 `0` 冒充成功。Reading 的书签区允许保存当前已实际呈现页的具名书签，并可按稳定 `Bookmark.Id` 定位，或经明确确认删除所选书签；空白名称使用既有默认名，名称最长 256 字符，同名书签保留各自不同 ID。Reading 不因此开放页序、目录编辑或其它 Editor 写入口。同一页且同一有效 offset 不产生新版本；首帧尚未结算、恢复失败或关闭前迟到旧页结果不得把已有非零 offset 改写成默认 `0`。正常关闭会等待已受理写入，并对同一已显示、已结算且仍属当前会话的单页位置做最后一次有界保存；用户明确回到页顶并产生稳定回执时允许保存真实 `0`。关闭意图会停止接纳新的导航和书签提交，取消不会撤销已提交的事务。正常关闭成功后，只要投影时 Inspector 仍单选同一资产，绑定、源版本/SHA 一致且接收较新的进度版本，就把权威 progress 投影到轻量详情，不重载或改写其它字段。

只有独立 Editor 的页面列表持有键盘焦点时，Ctrl+Z/Ctrl+Y 才复用原 Undo/Redo 命令；Shift、Alt、Windows 修饰键或按键重复不触发，原按钮通过 Accessibility AcceleratorKey 公布这两个组合。

独立 Editor 的页序工具区（`EditorToolsVisibility`）提供“起页”“止页”输入与“应用范围”按钮，文案来自 `UiTextKey.ComicReaderPageRangeStart/End/Apply` 的中英文资源。输入变化或 IME 组合本身不提交：只有显式点击按钮，或焦点精确位于任一范围输入框、无 Ctrl/Shift/Alt/Windows 修饰键、事件尚未处理且该输入框的 IME 组合未活动时按 Enter，才调用 `ComicReaderViewModel.TryApplyPageRangeSelection()`。两端去除首尾空白后均须为非空的 ASCII `0`–`9` 十进制数；前导零按十进制解释（如 `002`–`003`），起止页码是当前页数内的 1-based 闭区间且起页不大于止页，起页等于止页时可选单页。空白、正负号、小数、全角或其它非 ASCII 数字、零、反向、任一越界和整数溢出均整次拒绝；错误提示当前合法页数范围，并保留原手选、主选页、移动目标、选区版本、当前页和预览，不截断也不部分应用。

合法范围在替换选择前重新核对当前 Editor 会话、非忙碌、无清理失败、未触发 HostStop seal、当前已验证的加载代次、`_pageRowsSession` 与 `_session` 一致，并逐项确认 `Pages` 的稳定 `PageId` 与 `Volume.DisplayPageIds` 的当前页序相同。实现以 `HashSet` 和当前页序的连续索引切片重建整份选区，复杂度为 `O(n)`，不引入逐项线性 `Contains` 扫描：`SelectedPages` 保持当前页序，范围起页成为 `SelectedPage`，选区摘要与命令状态随之更新。控制层先把 `PageList.SelectedItem` 设为起页，再以主选页置首的选区投影同步 `PageList.SelectedItems`，因此整段仍保持 `Extended` 多选且列表主选与 VM 一致；`_syncingPageSelection` 覆盖这两步，忽略控制层自己触发的原生 `SelectionChanged` 回调，避免回调把整段选择改写为单项。活动页面拖拽（包括指针已按下但尚未达到拖拽阈值的待定状态）、拖拽提交进行中或提交取消尚未收束时，按钮和 Enter 路径均在控制层直接拒绝。换书或换源会清空范围草稿与错误；当前漫画的同源重排保留草稿，应用时按新的当前页序重算。范围选择只替换选区，不排序、不提交页序、不改阅读进度、书签或历史，也不改变当前阅读页、图像或页面打开状态；原手选、拖拽、Undo/Redo、PageList 快捷键及其它 Editor 命令保持原语义。

范围面板位于 Editor 工具区内部，采用可伸展的双列输入和随内容换行的纵向卡片，不设置固定输入宽度，由 `ComicEditorWindow` 的纵向滚动容器承载；起止标签、按钮名称、输入框 AutomationId 和错误文本的 Polite live region 供键盘、键鼠与 UI Automation 使用。当前定向测试覆盖解析边界、整次拒绝保留原选、起页主选、当前页序与稳定 `PageId` 映射、重排后范围与原 Undo、换书/换源、过时行、忙碌/清理失败/HostStop、拖拽门、列表主选同步及 2048 页线性切片；这些 VM/结构检查不等于真实 720×600 窄窗、原生 ListView 选择回调、IME 或拖拽竞争的实际桌面验收，后者须单独执行。

独立 `Reading` 还提供按当前显示顺序解析的 1-based 页码直达。页码框和“转到页面”按钮只在 Reading 公开显示；按钮与未组合输入状态下的 Enter 共用同一个 VM 提交路径。空白或非整数输入、超出 `1..页数` 的范围给出独立页码消息，当前已显示页只清除旧页码消息，均不调用页面解码或写入；取得串行门后若输入已经变化，旧 Draft 的错误不会覆盖新文本。合法新页重新核对 session、binding、Asset、source version/SHA 与 `OrderVersion`，同会话页序变化会拒绝导航，session/源失效则静默退出；仍有效时按当前显示序解析稳定 `PageId` 并复用既有导航、视觉回执和阅读进度 CAS。取得门后已进入关闭、图像解码失败或迟到结果不会提交，页码消息也不覆盖共享观看/保存状态。稳定阅读画布只在 Reading attach 时成为可 Tab 到达的页面视口并具有双语可访问名称，解绑时恢复原样式默认。Reading 的导航区另提供同父容器的“从左到右／从右到左”可键盘单选，默认兼容从左到右；选择只存在当前阅读窗口 VM，不写 schema。只有画布本身实际持有焦点且没有 Ctrl、Shift、Alt 或 Windows 修饰键时，左/右方向键才按当前阅读方向映射既有逻辑前/后页命令；方向选择不改页号、图像、页序、稳定 PageId 或阅读进度。页码框、IME、缩放、书签、PageList、Editor 和其他窗口保留各自键盘行为，动态页面图像替换不替换画布焦点宿主。

生产画面的展示回执不再把 `ImageOpened` 当作唯一完成事实。每页 `Reading` 使用唯一 `Image` 保存创建时的原 managed `ImageSource` 引用和意图代次；`ImageOpened`、`Loaded`、必要的 `SizeChanged`、`LayoutUpdated`、根 `Changed` 与 `EffectiveViewportChanged` 只触发重验。确认要求同一实例、非零 bitmap 像素尺寸、当前根 `IsHostVisible`、已加载、有效祖先可见和正布局尺寸；随后把图像按当前变换后的 bounds 投影到当前窗口根，与根 bounds 及沿途每个 `ScrollContentPresenter` 的真实 bounds 做正面积交集，从而涵盖内外视口与缩放，而不把 `EffectiveViewportChanged` 的首次投递当作硬等待。适配尺寸先发生在专门的 source/size/layout 路径，确认本身不再改尺寸后读取稳定 actual bounds；缺失解码尺寸时的 1×1 占位不能当作显示。替换、卸载、关闭、换页或代次失配后不接受旧事件，首次确认后会卸下本页评估事件；当前页发生 `ImageFailed` 时只撤销尚未提交的展示、清空图像并保留当前 PageId/页位以显示现有重试，后续布局不能重新确认，已经进入写入流程的事务不被倒写为取消。该证据只表示控件与内外布局视口内可见，不宣称操作系统遮挡或最终扫描呈现已实测。新页会清除上一页的成功状态，并依次使用“等待页面显示”、单页非零位置所需的“正在恢复页内位置”、实际写入后的“已保存”、同页无需新版本时的“当前页已是保存位置”，或带原因的未保存状态。`Reading` 的状态行放在页码与页面身份下方，页面为空时只由页面中央占位显示；非 Reading 模式继续使用原底部状态区，同一状态不会在读窗内重复显示。

阅读器不再把页面自然像素尺寸直接放进窄检查器。页面视口在首次显示、视口尺寸变化和图像打开时读取当前已解码 `BitmapSource` 的 `PixelWidth/PixelHeight`，按可用宽高计算同一显示比例，并把可见背景、描边和圆角画框收在原图纵横比的居中 frame 上；外层视口只负责测量、滚动和空状态占位。缩放滑杆实际驱动 `ScrollViewer.ZoomFactor`，超过视口后使用横向/纵向滚动。独立窗口的 Row1 再用有限可用高度收紧画框，列表、进度、操作和真实滚动仍保留。检查器只保留封面、已保存页位、继续阅读、明确的“打开漫画编辑器”入口，以及只对当前选中资产重取 reader 的重试入口；首图未解码时显示实际空态和当前页重试，不把泛化的 `Ready` 文本当作图像已显示。完整排序、多选拖拽、批量移动/反转、Undo/Redo、页面总览及 reconcile 工具只在 `Editor` 模式显示。独立阅读和编辑都使用独立 `ComicReaderViewModel` 与 reader session，不再以 `ContentDialog` 充当独立窗口。一个 Host/资料空间同时只允许一个活动独立漫画窗口，窗口模式参与同卷互斥；相同目标、相同模式重复打开激活原窗口，不同模式、不同资产或来源变化给出明确提示，主列表改选不会改绑已打开窗口。每次 Load 开始立即撤销上轮目标资格。`NeedsReconcile` 保留既有 editor 特例；Active 只有在真实 source session 成功、仍属本次 load、同源且 Host 未封后才重新开放独立阅读入口，单页解码仍在其后。首图解码失败不等于来源目标无效，因此不要求 inspector 当前页成功解码才显示阅读入口；source 打不开、cleanup failure 或无已验证 session 不露可提交入口，只保留外层错误。开窗使用当前 page lifetime、page token 和本次 opening token；等待期间切换选择或离开页面会取消尚未创建窗口的请求，已经合法创建的独立窗口不被本页候选变化关闭。请求固定上述目标，并在新 reader 实际加载后复核。

阅读控制提供以下真实服务操作：

- `Reading` 模式的成功页面在窗口激活且对应页面通过上述实际几何显示回执后，按当前 PageId、已结算 `PageOffset`/`Progress.Version` CAS 保存。单页自动续读和用户显式打开已有书签可以形成非零页内结算；普通连续滚动仍按页级 `0` 保存，连续布局新建书签只在显式保存时读取当前主阅读页的实际页内观测，不把该观测写成自动阅读进度。首帧或恢复中的临时 `0`、快速关闭和迟到旧代次不形成写入。`Preview` 与 `Editor` 的翻页、跳页和书签定位不保存阅读进度；
- `Reading` 的书签 Save、Rename 和 Delete 都要求当前窗口已激活、同源活跃卷、同一
  session/binding/source version/SHA，以及未关闭/未停机的 Reader admission 和
  UI lease。Save 额外要求所选 `PageId` 的图像与呈现代次已通过实际呈现回执；连续布局还要求一个与当前主页面/图像/呈现代次/会话绑定、滚动已稳定且实际内容与视口有正交集的书签位置观测，缺失或失效时零写入并允许用户停稳后重试；
  Rename 只更新已存在的同一 `Bookmark.Id` 行的标签，必须精确匹配旧
  `PageId`/`PageOffset`/旧标签，其中历史旧标签的 `null` 或空字符串保持原样参与
  条件匹配，绝不先归一成另一种值；新标签必须非空且有界。Delete 先从阅读窗自己的
  `XamlRoot` 显示卷名、书签名和 1-based 物理页序，默认按钮为取消；取消零写入。
  确认后重核当前阅读会话、卷、来源版本/SHA、HistoryVersion、加载代次、单调书签选择
  代次及同一 `Bookmark.Id` 的完整旧记录，再只删除被确认的一枚。换选 A→B→A、关窗、
  书签失效或重复点击不能复用旧确认。成功回执必须来自同源状态、
  `HistoryVersion == expected + 1` 和唯一书签差异，随后只合并可信书签集合与
  HistoryVersion，保留当前图像、PageId、进度和页序。VersionConflict 等非成功结果
  按实际状态报告，不自动重试；同源且页序一致的较新权威状态可同步书签/History 供
  显式再操作，页序或显示集不一致时不合并并提示重新打开阅读窗口；Reading 书签结果
  在书签区独立显示，不覆盖阅读进度状态。Editor 的书签删除按钮维持既有直接写路径，
  不使用阅读窗确认，也不占用页序 Undo/Redo；
- Zoom 只改变界面缩放，不改归档内容；
- Source、Natural、Custom 三种页序。首次由服务给出自然序，Source 只在用户明确选择时切换；
- 页面总览支持 Extended 多选、Ctrl+A、真实鼠标行拖动以及“选择目标页后移到其前/后”。拖动不再启动原生 OLE/DataPackage 路径；PageList 通过 handled routed Press 从实际 `OriginalSource` 确认当前 `ListViewItem`，再以 `ItemFromContainer`、`ContainerFromItem` 和当前页面对象核对按下行，并快照既有 Extended 选集。超过经 DPI 缩放的系统拖动阈值后，同一 pointer 已由当前行、PageList 或可信内层 viewport 持有时只借用观察，不抢夺也不显式释放；缺少这些已有所有权时才由内层 viewport 捕获。陌生 owner、捕获失败或行已换代均取消，未选行只拖一行，已选成员按当前显示顺序形成固定页面块；
- 拖动落点遍历 PageList 当前已实现的 `ListViewItem`，不采用全窗或层叠 `hits[0]`；每个候选同时要求反向 `ItemFromContainer`、正向 `ContainerFromItem`、当前页面集和同一容器一致，随后按真实内层列表与外层 editor viewport 裁剪，并用当前 host pointer 对该行实际 bounds 判断上下半。目标行上下半决定插入提示线位置，原选中块内的行不能成为目标；提示线可夹入可见边界，但视觉裁线不反过来拒绝仍真实可见的行。滚轮不被消费，实际 `ViewChanging/ViewChanged` 期间隐藏提示并禁止提交，相关滚动视口稳定后按固定 host pointer 与当前几何重新计算；不加入自动滚动框架；
- 正常左键释放只调用一次既有 `MovePagesBeforeOrAfterAsync`，并重新核对同一 VM、Asset、SourceVersion、OrderVersion、活动卷状态、当前行容器和页面对象。自有捕获的 Lost 立即取消；借用行/PageList/内层 viewport 的捕获若在原生 LeftButtonReleased 前先 Lost，只在左键已抬起时排一次同手势、同 pointer 的纯取消回调，让同步真实 Up 先行决定提交，延期回调本身绝不写入。离开列表、普通点击、Ctrl/Shift 选择、触控、键盘、取消、换源、重载、卸载或未活动卷不提交；放到相邻原位等价的顺序也不会发起写入，避免制造无效历史快照或截断 redo；
- reader 根级 Escape 会在缩放、书签等子控件持有焦点时取消尚未释放的手势；独立 editor 失焦也只取消待定手势/插入预览，不取消已经由有效左键释放进入写入门的事务；
- 仅认证隔离产品子进程、显式诊断环境开关和当前 08 源 SHA 同时匹配时，页面列表旁显示固定高度、不可交互、不持久化的一行手势状态；普通窗口和普通源不显示，状态文本不含路径、页面 ID、marker 或 token，也不改变点击、选择或提交；
- Alt+Up/Alt+Down 把所选页面块移动一格，Ctrl+Shift+R 反转所选页面在现有槽位中的顺序，Enter 转到主选页面；
- 阅读进度仍以当前页索引/总数的只读 `ProgressBar` 保留 Range 0–1、AutomationId 和名称；实际可见填充与唯一端点由同一受控轨道、同一标准化值和同一实际轨道宽度导出，端点中心跟随填充末端并在 0、1/3、2/3、1 及窄宽下夹在轨道内。主题/高对比资源继续生效，端点不参与布局，不改变阅读视口的横向/纵向滚动，也不再使用固定右端标记；
- 名称排序使用归档真实 `EntryName` 与既有 culture-independent 自然比较，提供自然升序和降序。时间排序消费 manifest 的可选 `PageTimes` 最后修改证据并提供升/降序：未知和不兼容时间页始终置末，同为可比较时间时以自然名称和源顺序稳定决胜；ZIP wall time 的时区未知警告、目录 UTC 与质量/Unknown 由上游 facts 明确表达，不构造创建时间；
- 基于 `OrderVersion`/`HistoryVersion` 的 Undo、Redo；
- 目标页序与当前显示顺序及当前 `OrderKind` 相同是 no-op：不新增 order snapshot、
  不递增 `OrderVersion`/`HistoryVersion`、不截断既有 redo 分支，也不更换当前快照。
  正式 store 先执行 CAS/身份/来源与 permutation 验证，再按稳定 `PageId` 判断同序
  no-op；VM 只在收到该未变化结果后提示“页序没有变化”。因此错误来源、旧版本、取消或
  不同 `PageId` 的同名页面不会被吞成成功。后续 Undo/Redo 仍以上一次真实编辑为目标；
- 在 Editor 或 Reading 的当前 PageId 保存书签，并可转到、重命名或删除所选书签；Reading
  在连续布局保存时使用当前主阅读页的稳定页内观测，单页继续使用其既有视口契约；
  Reading 的 Save/Rename/Delete 仅按上述专用门执行；
- `NeedsReconcile` 时不打开归档，显示旧/当前 source-version、可审阅 mapping、候选和显式 resolve 操作；预览被截断时可按 64 项分页继续加载候选，已选 PageId 不因初始预览缺少该项而丢失，用户后来明确选择、清除或拒绝也不会被后续分页恢复的旧选择覆盖；
- source type changed 或 metadata unavailable 时关闭阅读入口，不猜测自然页序，也不补默认进度。

进度、页序、Undo/Redo、书签和 reconcile 都属于用户元数据写入，执行时取得共享 `IUiWriteGate` lease；关闭 UI 写入口后不会继续发起新操作。打开独立阅读或 editor 前，桌面写所有权门先阻断同 AssetId 的 inspector 新写入并等待已有写入完成，随后该窗口独占此漫画的 reading/order/bookmark 写入；详情 VM 即使命令仍可探测也会在执行点被拒绝，而不是依赖隐藏按钮或版本冲突。窗口目标会先完成实际 reader load 并核对固定 binding、Asset、source kind/version/hash，之后才创建和激活公开 Window；核查失败不会短暂开放未验证的 commands。正常关闭先撤未成立的打开请求，再关闭窗口 session 并排空其进度提交，最后释放窗口所有权；窗口原生 Closed 只作为 native 状态，只有 preference/AppWindow delegate 解绑与 reader detach 的 cleanup receipt 全部确认后才完成关闭等待，cleanup 失败会 fault 本次等待并保留 session/ownership。开窗期间用户先关闭窗口会同步否决尚未完成的激活等待，不形成窗口与协调器互等；激活确认前也不提交首屏阅读进度。打开、关闭、窗口原生关闭或所有权释放若未能完成清理，则保留 session/ownership，供后续关闭和 HostStop 门再次处理；后续只重试未确认的 window cleanup，不再次关闭已关闭的原生窗口。HostStop/空间维护开始后，同一个 admission seal 会拒绝 inspector 或独立窗口的新 Load、session、进度与 thumbnail 开启，直到该 Host 被释放；普通页面卸载或选择变化不会触发该 terminal seal。

页面卸载还会显式释放当前 inspector `ComicReadSession`，避免下一个候选继续持有归档读取句柄；页面 `Loaded`/`Unloaded` 通过单一生命周期门串行执行，旧异步卸载不会在新页面复入后晚到关闭新 session。`Unloaded` 在等待页面 gate 前先同步退订 AppliedQuery、撤销旧 filter intent 并取消旧命令，避免旧离页等待结束后作废已建立的新 Search activation；真正的 pending joins、Metadata flush 和 reader close 仍在 gate 内串行。正常复入保留已加载的当前候选资料，并按同一页面寿命、单一选中 ID、selection/reload/restore generation 和活动生命周期重新取得同一漫画 reader；该刷新不强制重读整段元数据，也不改写仍在编辑中的资料。若返页等待期间已发生选择变化，页面保留 pending selection，并在新 page token 建立后补投，防止 grid 已选新项而 Inspector/DTO 仍停旧项。同一资产的重复重试由页面单次 pending 门和 VM restore generation 共同限定，较早的 `GetDetailsAsync` 或 reader 完成不能覆盖较新的加载状态；当前资料重取异常会显示明确失败。切换当前选中项时，页面只先撤销旧 reader 的呈现权，不等待或改写 Metadata；新详情读取期间不会继续显示旧漫画的图片、编辑入口或重试入口。reader 控件只展示当前 active session 或显式 `NeedsReconcile`，cleanup failure 与未验证旧 Volume 不提供公开图像。关闭 editor 会等待其正在解码的 thumbnails、排队操作和 content/session 收束。异步事件边界分别记录 refresh、preview、metadata flush 与 reader cleanup 失败并继续执行必需清理，不以 cleanup 异常覆盖原 metadata 失败，也不依赖全局未处理异常传播。session dispose 首次失败会形成 VM 生命周期内的 sticky cleanup failure：已发布和尚未发布的失败 session 引用都保留，不把随后可能成为 no-op 的 Dispose 返回当作新的释放证明，不允许 Reset/Load/关闭阶段把它改写成成功，并禁用翻页、页序、历史、书签和 reconcile 命令。命令执行入口会在等待串行 gate 后再次拒绝，早期参数提示及 reconcile 内部 reopen 后的成功消息也不能覆盖清理诊断；不能仅依赖禁用态 UI。应用关闭协调器在停止接收 UI 写入后，由 reader shutdown composite 先关闭所有 editor、再关闭 inspector，并在 media drain 和 host stop 前确认；空间维护/迁移也在 HostStop 前执行同一 editor 关闭门。未确认关闭会令整体 shutdown 不完整，使 App 不提前释放 managed lease。

阅读器对数据库设置中的库目录与本次不可变 `ComicLibraryBinding.LibraryRoot` 使用同一个 `IRootIdentityProbe` 验证为现存目录，并在两个 probe handle 仍存活时比较 Windows volume/file `RootIdentity`。因此盘符路径、卷 GUID 路径或大小写不同但确实指向同一物理目录的绑定可以读取；Unknown、NotFound、ancestry 未证明或物理身份不同仍 fail closed 为 `comics.context_mismatch`。这不是放开数据库路径、read-use、asset、相对路径或 reparse 守卫，也不把路径字符串前缀剥离当作 identity。

关闭主窗口时不再使用 force-exit 或提前解除 managed lease。`AppShutdownCoordinator` 的 `DesktopShutdownReceipt` 使用固定 EventId 2300 和枚举化 phase/status 记录 shutdown 开始、各清理阶段、deferred、terminal，以及 media unbounded join 与 host join 开始前的事实，并带单调 elapsed 毫秒；App 入口记录 closing、exit、defer reason、process ID 和 terminal-ready。receipt 不记录 token、用户内容、路径或任意 exception message；日志 provider/logger 失败在 receipt helper 内被 best-effort 隔离，不会改变 shutdown 或 app exit，也不会通过同一 logger 递归报告。receipt 也不改变现有 15 秒初始预算、后续 unbounded join、取消或 drain 顺序。

恢复来源或导入顺序与恢复自然顺序是两个独立、可撤销的操作。弱内容身份或仅名称 mapping 不会自动迁移阅读进度或书签；用户必须显式启用迁移并确认弱匹配。归档路径、页面重排和 checkpoint 都不授权物理重命名、改写或导出 CBZ。

页面总览只为 ListView 已实现（可见或预取）的页面行发起缩略图请求。根元素 `Loaded`/`Unloaded` 负责登记和取消，并把每行的精确请求句柄绑定到该行；旧行迟到的完成或卸载事件只能在字典仍精确指向同一请求时移除，不会清掉同一 PageId 的后续请求。编辑器使用独立 VM/control 实例，因此其选择不再通过同一 VM 与主检查器共享；每个实例自行维护完整选择版本、ListView 和 deferred 需求。VM 把待处理请求限制为 16 项并以单一解码门串行读取页面，解码缓存是命中即提升最近使用顺序的 LRU，最多保留 32 项。队列暂满而未获服务的 realized 页面进入 deferred 集，只在解码容量释放时继续排空；已服务后因 32 项缓存容量被淘汰的页面不会在同一需求 epoch 为腾挪缓存而自动重拉，只有后续 `Loaded`、选择变化等新需求才重新请求。因此每个实例的稳定需求会在有限次 decode 后静止，而不是由淘汰与容量通知形成资源反馈环。默认按图像方向把缩略图最长边降至 128px，并直接借用只读页面流的 WinRT adapter 交给 `BitmapImage`，不额外复制整页编码字节；decoder 不释放 adapter，避免其转发关闭 Reader 拥有的 managed stream，唯一外层 content 释放承担关闭所有权。每次 `OpenPageAsync(PageId)` 的只读流在解码完成或取消后立即释放；取得串行 gate 后以及打开、解码和发布结果前都复查 sticky cleanup、closing、当前 session、load generation、取消令牌与页面对象是否仍属于当前卷，旧结果不发布。首个必需流释放失败会取消本 session 的 thumbnail lifetime；已排队等待 gate 的请求也会被取消并在 gate 后再次拒绝，不继续打开新页面。滚动离开时取消，读取或解码失败只标记该行缩略图不可用，不传播成阅读失败，也不会排队解码整卷。关闭先停止接收新缩略图请求，再取消并等待已跟踪的解码任务收束，之后才释放 reader session；关闭令牌到期时停止等待并保留 session/缩略图 live-or-Unknown 状态，不伪报正常关闭。缩略图必需流释放失败独立于坏图，保留首个及附加失败内容/异常事实并进入 sticky cleanup，后续关闭返回未完成；普通 Reset 则继续等待真实 decode/drain。16/32/128 是请求、缓存与输出尺寸约束，不构成源码页大小或进程峰值内存上界，也不是解码延迟或真实 UI 帧率的 SLA；编码输入仍受下方 reader 限额约束。

该实现按微软 [ListView/GridView 数据虚拟化说明](https://learn.microsoft.com/en-us/windows/apps/develop/performance/listview-and-gridview-data-optimization) 区分 viewport 与 control 保留的非虚拟化项，不以“当前屏幕大约五行”假设 realized 数量。普通侧栏与展开视图各自持有独立的 deferred 需求集；共享 VM 的容量通知只排空这些未服务需求，不从全局 cache 淘汰反向制造需求。默认 ListView 虚拟化与有限高度依据 [WinUI ListView/GridView 优化说明](https://learn.microsoft.com/en-us/windows/apps/develop/performance/optimize-gridview-and-listview)；这些都只是源码契约，真实 item-range 通知、container recycling 与 Native 峰值仍需定向运行验证。

Desktop 已消费当前 Application 的时间事实/排序 helper；当 manifest 完全没有可用时间时两个时间排序命令仍诚实禁用并解释。共享持久层现以 source kind 区分 CBZ 与图片目录：`comic_source_files`、`comic_source_directories` 保留完整目录 inventory，页面行仅对 CBZ 写入 nullable archive 索引/压缩长度/CRC，原页面时间作为显式 facts 持久化；`ComicReadingStateMapper` 只从已加载 row 重建 common `ComicSourceManifest`/version state，目录不能从目标路径或缺失值补页、inventory 或时间。阅读 store 已通过 mapper 消费该持久状态。受控目录发布的 `IComicSourceStagingCapability` 在真实 staging lease 的有效 session/epoch 内产生只读 callback proof；staging operation ID 与 ingest transaction ID 保持独立语义。proof 带显式 `TemporaryWork`/`LibraryIncoming` kind，并关联对应 `.tracefold-work-{stageId}` 或 `.tracefold-incoming-{stageId}` operation-root identity、lease 创建 `directory-payload` 时记录的物理 identity 和原 manifest；live use purpose、cached kind、capability kind 与 proof kind 必须一致，publisher 不把可复制 DTO、非空 ID 或相同内容当作 ownership。legacy LibraryIncoming 只能使用 `DirectorySettingsService` 在当前 load/save 成功后通知同一 live session binder 的 exact library root；session 在现有全局锁内 fresh verify/reserve，并保存 private role identity 与单调 epoch，路径字符串或 DTO 不是授权。publisher 以 fresh physical ancestry 解析盘符与 volume-GUID 两种合法路径拼写；移动前后用 Windows volume/file identity、完整 inventory 和内容 hash 核验。TemporaryWork 与 LibraryIncoming 的 payload 到最终 library 子项移动仍要求同卷，不能跨卷移动；LibraryIncoming 用于先把外部来源复制到当前 library 卷的受限 incoming。该实际跨卷来源链仍待真实运行验证。post-move rollback 仅在 target 仍具有原 payload identity、不含 reparse 且完整 manifest 未变时执行，否则保留 target、staging evidence、原 primary/cleanup failure 与已发生 move 事实。typed `CommittedComicSource` 携带同一 staging operation 证明、原 manifest 与显式 kind。`EfIngestStore.CommitComicSourceAsync` 再核对持久 stage-operation id、kind、inventory、页面 ID 和内容 hash，不使用 CBZ-only reader，也不以发布目标重新采集原时间。目录 recovery 在已持久 target 与完整 manifest 均匹配时，还比较持久化 `PreCopyRegistration.PayloadIdentity` 与 observed target `PhysicalIdentity`；一致才走 typed DB commit，任一 physical identity 缺失或不一致保持 `Unknown` 并 fail closed，不据 manifest 相同宣称物理归属已验证。更早的 created/staged 状态缺少可重建的 live staging capability 时 fail closed 为 blocked，不调用文件式 resume。目录 cleanup 只处理 exact owned staging root，并在 cleanup 18C3 等不匹配时 fail closed；清理 payload 前复核原 manifest，不会把保留的用户 source 当作 Inbox 文件清理。library availability 由持久 source kind 标为文件或图片目录，目录按目录属性、缺失和 reparse 规则判定，不沿用文件 probe 的 `InvalidPath` 结果。显式目录选择 UI 与用户确认编排已进入源码；目录 replacement backup、实际运行和视觉行为仍需按现有事务链接入验证，本页不把这些源码接缝宣告为已验收的完整时间或目录导入链。

桌面显式目录导入使用 `IExplicitComicFolderImportService.PreviewFolderAsync(source, importPageOrder, ct)` 获取页数、source kind/length/hash、建议目标及可导入状态；确认后只调用 `ImportPreviewAsync(preview, confirmation, ct)`，不向 UI 暴露或要求拼造 `IngestPreparation` / `IngestExecutionPlan`。Library 页当前以“导入漫画文件夹”按钮调用真实 folder picker，预览面板显示 source、页数、kind、大小、hash、可编辑目标名与可用性，并在确认/取消及 scan/import active/pending 状态下消费稳定结果；取消预览不删除 source。目标显示、确认资格和实际提交统一使用输入值 `Trim()` 后的名称；该名称精确等于服务建议值时沿用预览的可用/冲突结论，真正不同的名称进入最终导入服务重查，空名称不放行，冲突建议外包空格也不能绕过。建议名本身带合法前导空格时，因提交口径会 `Trim()`，界面先显示实际目标名与重查提示，而不沿用建议名可用性。每次编辑都同步刷新目标状态和确认资格，输入值经 `Trim()` 后恢复到建议值时恢复其原始可用性文案；不因键入新增预览或目录 I/O。确认命令先置忙再刷新同步状态，后续继续走共享 UI 写 lease；应用停止接收 UI 写入时保留有效预览、显示关闭状态且不调用导入 facade。Import 在 shared exclusive gate 之后重新加载 settings/source/physical roots，并把 live writer session/claim 与 inbox/library/work 的物理身份纳入 preview fingerprint；仅路径和内容相同但 space/session/folders generation 已变化时预览失效。当前 facade/EF 接缝已在源码接通；显式导入服务的历史结果仅作历史证据，不代替当前验证；当前正常 Legacy per-confirm 使用 `LibraryIncoming`。由正式桌面 picker 触发的端到端窗口、数据库事务、产品或视觉行为仍留待实际人验。源码中的顺序为：先创建隐藏 display-name draft；executor 持久创建 Created `IngestOperation` 并保存完整 intent（source/library canonical 与 physical IDs、target、review fingerprint、manifest/PageTimes、managed claim 或 legacy owner/epoch/lease）；stager 创建空 `directory-payload` 并取得原 payload identity；pre-copy callback 在同一 Created operation id 下写入独立 stageId、kind、outer/payload paths 与 physical IDs；callback 成功后才 inventory/copy/verify，随后 `MarkStaged`、typed publish/DB 并继续复用该 Created id。callback 失败或 DB ack Unknown 时不复制。intent 只接受当前单一合法 Legacy 或 Managed writer reference；双 session 以 `explicit_import.multiple_space_sessions` 拒绝，缺失或 Unknown owner、空 process epoch/lease、Legacy 缺 owner instance 或 Managed 缺 space ID 都以 `explicit_import.not_ready` 拒绝，不写 `WriterOwnerKind.Unknown` 或空 owner。缺少有效 stage 归属的 Created/Staged 目录 recovery fail closed 为 blocked；metadata 仅为证据，不是 staging capability。LibraryIncoming 旧 no-callback 路径会在 acquire 前拒绝；LibraryIncoming 及其中间 incoming 容器不作为正式资料列表、备份原件或 D1 originals 条目；内部暂存外层（Windows 目录，未设 Hidden 属性）可能保留在正式 Library 根，但未列为正式资产。source、OriginalTimeMap 与完整 inventory 保持。失败后的 active-operation lookup 明确区分 found、confirmed-not-started 与 unknown，只有 confirmed-not-started 可丢弃 draft，lookup unknown 保留已有 ledger evidence，不压成未开始。source 始终保留，cleanup 不会把所选显式 source 当作 `InboxSource` 删除；确认结果提供稳定 outcome/error、operation/asset identity。`CoordinationStatus` 同时报告 Inbox scan 与 explicit import 的 active/pending 状态，`ScanInboxService` 和显式导入共用 `IInboxExclusiveWorkGate`。`ExplicitComicFolderImportService.RejectConfiguredRootOverlap` 只拒绝 source 等于 Inbox 根或包含 Inbox 的祖先；严格 Inbox 后代允许，Library/Work 保持双向物理不相交。`LocalInboxFileCatalog` 只使用 `Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)`，因此所选 Inbox 后代目录不会被 scanner 递归拆成独立散页。LibraryIncoming 的 session mint 与 role epoch 已进入源码；旧同卷限制以及既有写入、恢复 guards 保持不变。跨卷来源与恢复链仍待专项验证；真实桌面 picker、产品行为仍留待人验。

目标反馈逻辑回归覆盖：恢复建议名时清除过时提示、`Trim()` 后排除外包空格冲突、建议名本身含合法前导空格时显示实际目标并重查、仅大小写变化也重查、取消或重选刷新 preview，以及通知内同步重入只触发一次。该回归使用合成 preview 与替身，不读取原始 CBZ 字节，不执行真实入库或 GUI，也不证明真实存储行为。

目录提交使用 per-confirm 的 `LibraryIncoming` 暂存目录（`.tracefold-incoming-*`），不在 configured Work 下 staging。受控目录样本的提交顺序为 `staged`→`filecommitted`→`databasecommitted`→`completed`，产生一个 active asset、一卷与三页，显示序按稳定页序（例如 `1,2,10`），原图片 source 保留；stage payload 与正式资产 FileId 相同且与 source 根分离，表现为同卷移动而非覆盖 source。重复导入同一目标返回 `explicit_import.target_exists`，不建立新 operation 或覆盖现有目标。导入后 Library 根内可能保留无 payload 的 `.tracefold-incoming-*` 空外层目录；它不进入正式资料列表、备份原件或 D1 original 条目，不能概括为所有相关目录均自动清理。该目录导入仍不证明真实桌面 picker、完整 GUI/视觉、用户工作区或跨卷/恢复链。

Reading 的书签区另提供按书签名称筛选的可键盘文本框和清空入口。原始
`Bookmarks` 顺序仍是 Editor 和写回契约的权威顺序；Reading 的可见投影另按本次
当前显示顺序中的 1-based 页号升序、书签原始规范化 `PageOffset` 升序、稳定
`Bookmark.Id` 升序排列。该顺序只在卷投影变化时重算，不在滚动、渲染或筛选输入时
重排业务集合；当前 schema 不允许无效或未映射页书签，防御性投影仍会保留这类异常行、
标记页位/页内位置不可用并置于末尾。

每项显示名称、当前显示页位和页内位置：保存偏移 0 显示“页首”，非零值以最多一位
小数、向上取整的近似百分比显示，极小非零值不会冒充页首；无效值显示不可用。页内
文字只是读取展示，实际“转到书签”仍使用该稳定书签的原始 `PageId` 和原始
`PageOffset`，不从显示百分比反推目标，也不按页名或过滤后行号导航。筛选和刷新不写
标题、页序、书签或阅读进度，不自动选首项或跳页。选中状态按精确书签身份跟随仍可见的
同一行，集合替换产生的空/旧回写不能覆盖用户后选；同源刷新保留仍可见选择及真实未提交
改名草稿，源名称已更新且用户未编辑时不保留旧名称。成功改名回执只在同一选择代次、
没有后续编辑、且当前 Trim 后文本仍是本次提交值时消费该草稿；提交后换选、给当前项
继续输入，或显式输入回原名称都会保留最新草稿，同时仍同步已提交的权威书签结果。
被过滤掉的选择与定位/改名/删除
命令同步失效，只有用户显式“转到书签”才导航。无匹配显示独立空态；从未有书签时不
误报筛选无匹配。Editor 继续按原始顺序显示完整书签集合并保留原编辑行为，不显示
Reading 专用筛选、筛选空态或页内位置提示。此行为不增加数据库字段或迁移。

Reading 书签区另提供可键盘到达的“上一个书签／下一个书签”按钮，按当前筛选后的
可见书签顺序逐枚跳读；Editor、Preview 和非书签控件不显示、不执行这两个 Reading 专用
命令。它们以当前选中的可见书签为基准；手选列表行仍只选中而不导航。没有选中项时，
“下一个书签”从第一枚可跳书签开始，“上一个书签”从最后一枚开始；到头不循环，相应
按钮禁用。切换筛选、清筛选或同源重排后按当前可见 `Bookmark.Id` 重新计算位置；隐藏
选择后保持空选，不自动选择或滚动，下一次显式命令再从当前列表首尾开始。若确有与所选
书签已保存名称在 `Trim()` 后不同的未提交改名草稿，两个跳读按钮同时禁用并显示可见的
双语提示，不丢失或把草稿带给别项；完成/提交改名或恢复已保存名称后恢复可用。

只有用户显式触发上述命令时才选中当前可见列表中的确切目标行，并复用原书签导航的
session、binding、源版本、顺序版本、门禁和进度路径：单页与连续阅读传递书签原始稳定
`PageId` 和原始 `PageOffset`，不从舍入百分比或显示序号反推；双页仍按原书签主页面与
伴随页语义，不改成页内偏移跳转。同页同名、同偏移但不同 `Bookmark.Id` 的行保持独立。
目标身份在串行门内重新核对当前选择、筛选投影、编辑修订、加载代次和卷状态；目标
选中通知触发的同步换选/改筛（即使又改回原目标）以及异步打开/解码阶段也按同一代次
复核，失效后不使导航生效或提交错误进度。忙、空列表、关闭、换书或旧投影/旧行回写
不会触发错误跳转。跳读本身不改书签、页序或存储，成功后的阅读进度仍由原有呈现回执
正常提交。书签区始终显示当前选中项在当前筛选可跳
列表中的序号/总数及该项可访问标识；仅上述新命令明确选中目标后，控件对该当前可见
实例调用不抢键盘焦点的 `ScrollIntoView`，普通筛选、刷新或手选不会强制滚动。

## 独立阅读进度列表

正式文件库提供独立的“阅读进度”入口。漫画模式只查询当前 Host 的活动漫画，不受文件库当前搜索、媒体筛选或选中项影响；打开和刷新列表不写阅读进度，也不复用资料栏的 reader session。列表通过 `IComicReadingProgressQuery.QueryAsync(offset, pageSize, searchText)` 一次取得可辨显示名、实际文件名、来源类型、稳定 `AssetId`、真实当前 `PageId`、按当前非 superseded 显示顺序计算的页位/页数及最近保存时间；`searchText` 在 SQLite 分页前按显示名或文件名过滤，`%`/`_` 按字面处理。默认每页 25 项，以 `HasMore` 向前翻页，不把某一页没有有效候选误写成整个空间为空。查找只在用户显式提交时开始，键入与清除不打开阅读器；只有点击“继续阅读”才执行原有精确 ID、来源身份和进度复核。阅读进度窗口另提供与“继续阅读”分离的“在正式库中显示”：点击时重新读取当前漫画记录，来源、当前顺序、页位、进度版本和保存时间必须仍匹配，再经同一 Host 的正式库 exact-`AssetId` 导航和列表/资料栏选中同步；成功后才请求把该 Host 的主窗切到前台。该动作不打开漫画阅读器、不播放、不写进度，也不重置阅读进度窗口的查找词或页号；换选、搜索输入或分页刷新、较新的主窗导航、Host 生命周期变化及迟到结果不会抢回焦点或报告成功。页面已经提交但所选行呈现或前台激活失败时，状态明确区分已发生的导航与失败，不做不安全回滚。

若入口建窗或激活实际失败，文件库页只在自身仍有效、当前页令牌未取消时显示局部双语错误；Host 已关闭、入口请求被取消或旧页面迟到失败不会占用或改写 Inspector 的当前媒体状态。

续读和在正式库中显示只接受该窗口本页的实际行。复核未完成时换选、编辑查找词、手动刷新、切换类型或关闭窗口会取消待处理的请求。编辑查找词本身不会查询或开书，仍可对原有效行再次点击续读。

每行的可见身份同时包含名称、文件名和短资产标识，同名漫画仍可区分。点击续读时先以 `FindCurrentAsync` 重新核对同一资产和 source kind/version/SHA；同版本要求同一 `PageId`，同一来源已有更高进度版本时沿用最新有效页，低版本或同版本换页会刷新列表并拒绝本次打开。随后只在该次点击中用当前 Host 的 `IComicReadingServiceFactory.CreateAsync` 取得真实 binding，并按最新卷状态构造现有独立阅读窗口目标；不会为列表每一行建立服务或打开 reader。`ComicEditorWindowCoordinator.OpenFromProgressAsync` 是独立于普通开始阅读的 route，在 session load 后、native window 创建或激活前复核活动卷、未完成状态、有效 `CurrentPageId` 和同一进度版本基准，取消、重选、关闭意图和关闭后的迟到结果均不得继续开窗。已打开的同卷同模式窗口可复用；关闭阅读窗口仍由原 reader/editor 所有权链处理。

页面加载失败后，旧页条目不再显示。“重试第 N 页”使用出错时的页码和已提交的查找词，保留尚未查找的新输入。切换类型会清除该重试入口。要从头浏览可点“刷新”，要改用新词可点“查找”。

进度列表自身每 Host 至多一个窗口；从正式文件库再次打开只激活现有窗口，普通重获焦点或重复激活不会暗中重置当前结果页。真实阅读窗口正常确认关闭并成功 drain 后，原 coordinator 会为该 Host 的已提交阅读进度发出一次本机变更通知；列表窗口已活跃时经同一 UI dispatcher 重查当前页，尚未活跃时只保留已提交版本并在下一次激活读取。该通知同时覆盖从列表和从正式文件库打开的阅读窗口；关闭、停机、开窗取消、异常清理或已失效列表不会消费回执。自动刷新在真正取得列表写入门时重新核对窗口仍活跃并读取当前页码，只处理尚未消费的提交版本，并只在同一资产和来源的新结果对象仍存在时保留有效选择；它不改变分页位置或绕过版本/停止门，等待或查询期间失活，迟到的页面和加载错误都不会替换当前选择、列表或提示，下一次激活时再读取未处理的进度变更。显式“刷新”仍会从第一页查询，并在成功时显示实际返回条目数；初次加载、自动刷新、取消和失败不会以成功数覆盖原有状态或错误。关闭时先同步停止该窗口的查询/续读意图，再等待自身 drain 并关闭。应用关闭或切换空间时，进度窗口先完成自身清理，再执行原 comic reader/editor、metadata drain 和 Host 清理；即使进度窗口清理失败，也不会跳过既有 reader、预览和其它 Host 资源清理。书签、页序编辑、资料预览和现有阅读记录语义均不变。当前实现未新增 schema、migration、持久诊断状态或轮询。

### 独立阅读窗单页、双页与连续滚动

独立 `Reading` 提供同父容器的“单页／双页／连续滚动”可键盘单选，初始为单页；Editor 与
Preview 不显示该选择。双页始终以当前稳定 `PageId` 为主页锚点，并以当前自定义显示
顺序中的紧邻后一页作为伴页；尾部没有后页时只显示主页。前一页／后一页在双页模式
每次移动两个主页槽位，例如五页的 `1+2`、`3+4`、`5`；页码直达、书签定位和切回
单页都保留实际主页 `PageId`。从左到右时主页在左，从右到左时只交换两页的视觉列，
既有物理左右键映射仍由阅读方向决定。

伴页按同一 session、绑定、源版本/SHA 与页序按需读取，不改变选择、不打开整册，也
不提交阅读进度；主页仍只有在窗口激活并通过实际图像显示回执后才保存进度。关闭、
换源、快速翻页或页序变化会取消旧伴页读取，迟到结果不能发布到新页组；伴页读取或
显示失败时主页仍可继续阅读。只有主页与伴页图像同时可用时才并存显示，不使用整册
预打开或第三方阅读引擎。偶数页尾把最后一页显示为伴页时，阅读进度仍只记录主页并
保持未完成；用户通过页码、书签或切回单页把最后一页变为主页后，才按该主页的实际
显示回执记录完成状态。

`Reading` 的单页和双页模式另提供可键盘操作的“适合宽度”开关；`Preview`、`Editor`
和连续滚动不显示该开关。启用后单页按视口可用宽度重算显示尺寸并保持原纵横比；双页
则扣除外框两侧共 2 DIP 和两图间一次 4 DIP 间距后，把内容宽度均分给两栏，两图各自
保持纵横比、顶部对齐并允许纵向滚动查看高竖页。有效伴页存在时按上述两栏显示；只有
主页、尾部无伴页或伴页尚未就绪/失败时，主页暂时占满单页内容宽度，不保留空白半栏，
迟到有效伴页再按同一组身份重算。从左到右和从右到左只交换两栏视觉位置，不改主图
`PageId` 或图像内容。窗口宽度变化会重新适宽但不退出模式；同一双页阅读窗内翻页和
切换阅读方向保持已启用的适宽。进入适宽前优先记录当前真实
`PageViewport.ZoomFactor`；只有该值无效或不可用时才使用有效的 VM `ZoomFactor`，
并把恢复倍率限制在 0.5–3。适宽模式把外层实际缩放固定为 100% 并临时禁用倍率滑杆及
原生缩放，避免页面尺寸和 `ZoomFactor` 双重缩放；关闭适宽或切出当前 Reading 模式时，
同时恢复 VM 与真实 `ScrollViewer` 的倍率，并回到原有整页适配。单页与双页互切、
切到连续滚动会退出适宽并恢复原手动倍率；换书、
关闭或解绑阅读画布只清理适宽状态，不继承或恢复上一本书/上一会话的倍率。只有单页的
非零书签恢复可自动启用适宽。翻到新的页组合理会回到页顶，
非适宽且当前分页已经确认呈现时，窗口 resize 只重算页面尺寸并保留原生倍率；
原生 `ViewChanged` 的有效倍率会同步回 VM，随后不会因 resize 再写回旧滑杆值。
用户手势会使排队中的旧缩放/滚动回调失效，迟到伴页、方向切换或窗口重算不会把已滚动
的用户拉回页顶。纯布局操作不额外读取页面、不写进度或额外持久状态，也不把伴页当作
阅读进度。

单页阅读的命名书签同时保存规范化页内纵向位置。控件只在同一已发布
`PageId`/图像、会话、源版本/SHA、加载代次和阅读窗激活票据仍有效时，以真实
`ScrollViewer.VerticalOffset / ScrollableHeight` 计算 `[0,1]` 比例；无纵向可滚范围
时记录顶端 `0`，末端记录 `1`，负值、非有限值和越界值夹紧。旧书签的 `0` 继续有效并
回到页顶，数据库字段和 schema 不变。打开书签后仍先走原稳定 `PageId` 导航和实际页面
呈现回执，再恢复比例；如果当前手动倍率已经产生可滚范围，就保留该倍率。只有非零比例
在页图像已经呈现但当前没有纵向可滚范围时，才为该次恢复启用单页“适合宽度”作为回退。
恢复票据按呈现代次和页身份单次消费，页内位置仍以实际 `ViewChanged` 结果为准；滚轮、
指针按下、缩放滑杆变化、适宽开关、关窗、换页或新导航会撤销旧票据。旧布局排队的缩放
回执带独立增强票，恢复完成、用户手势或新页将其作废，不能事后把视图拉回页顶。恢复
失败时书签页仍可使用，并显示明确的页内位置未恢复状态。同一规范化页内位置也用于
单页自动续读：首帧默认布局、尚未收敛的 `LayoutUpdated/ViewChanged` 或快速关闭不能把
已有非零值提交为 `0`；稳定滚动到目标后才形成可提交观测。用户明确回到页顶并用稳定
`ViewChanged` 确认 `0` 时，正常关闭可保存该真实位置。双页、连续滚动和编辑模式不消费
书签页内位置，也不扩大本段所述的自动进度语义。

连续滚动使用当前自定义显示顺序的虚拟化页面列表，可滚轮或滚动条跨越相邻页面、反向
回看和继续向前。VM 只保留当前可见页及前后各一页的解码图，窗口移动时仅清理离开上一
窗口的条目；页面读取仍在同一已验 session、绑定、源版本/SHA 与页序内按需进行，不预开
整册。程序化页码、书签或目录跳转会先绑定目标 `PageId`、会话、加载代次与请求代次；
目标容器真正进入实际视口前，旧视口回调不能改写目标，之后普通手动滚动恢复。打开已有
非零页内书签时，控制层从目标页面 `Image` 的实际 Uniform 内容矩形取 top/height，并把
它投影到连续 `ScrollViewer` 的 viewport。页内行进范围只取该图像内容高度减视口高度，
不使用整列、整列表或父布局的 `MinHeight`/padding；父级信箱留白不算图像。
`ScrollIntoView` 或 `ChangeView` 的返回值不等于已恢复，必须在同一页图像仍呈现后重新
量取实际 normalized offset，达到容差才完成票据；短图、目标未呈现、来源/代次失效或
目标被布局边界截断时保留页面但显示“无法恢复页内位置”，不伪报成功。用户指针/滚动键、
新目标、关闭和换书会撤销旧恢复票据；A→B→A 的迟到 A 结果不能清除或完成 B 之后的当前
票据。页面回收按元素原绑定身份解绑，旧页图像不会被当成复用后的新页。只有实际可见
主页面通过图像呈现回执后才保存阅读进度或书签；下一、上一预取、失败页、迟到旧解码和
只滚动到占位页均不写进度。普通连续滚动不发布非零 offset。单页/双页切回使用同一主
`PageId`，关闭、换书或切回其它布局会取消连续窗口读取。

## 验证边界

源码测试覆盖阅读窗书签删除与确认写入门、同名不同页书签、取消/确认、旧确认失效、独立阅读进度列表、页码直达与画布方向键、具名书签、单页/双页/连续阅读切换、阅读器关闭与进度刷新，以及真实 SQLite 的查询/映射边界。现有 `ComicEditorWindowCoordinatorTests` 等测试还定义同一窗口/不同资产、同 AssetId 写所有权与 drain、重复打开激活、来源变化拒绝、cleanup 失败后所有权保留与重试、HostStop terminal seal 等接缝。

这些测试不打开真实 WinUI 对话框或阅读窗，不代替真实键盘焦点、IME、无修饰方向键、视觉呈现、窗口关闭/清理时序及真实用户数据库的受控验证。真实 SQLite 业务读写、reader/store 全链与完整视觉矩阵仍须在隔离产品运行中确认。

以下能力保持明确边界：

- 图片目录作为一卷仍需显式入口与事务；目录入库、运行中读取和迁移前关闭门需要单独验证。
- 自动扫描中的 TopOnly 断言只证明该入口在指定输入下未创建散页，不等同于通用或持久 exclusion，也不证明未来递归扫描安全。
- 书签、页序与阅读进度的完整历史集合及恢复导入顺序仍需独立验证。

Windows App SDK 2.3.1 解析的 InteractiveExperiences 2.1.3 本地元数据声明 [`Microsoft.UI.Windowing.AppWindow.SetTaskbarIcon(string)`](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.appwindow.settaskbaricon?view=windows-app-sdk-2.0)。当前源码在同一 ICO 路径上同时设置窗口图标和任务栏图标；实际 Shell 任务栏/预览图标表现须在受控桌面环境确认。
