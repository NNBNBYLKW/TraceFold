# 统一搜索源码接缝

桌面统一搜索只在当前 Host 和当前空间内查询待入库、当前可列出的正式文件库项目及词表条目。入口是 `ShellPage` 顶部搜索框的 Enter 或“搜索”按钮；打字本身不触发查询。空内容不会调用后端。实现位于：

- `apps/media-desktop/src/TraceFold.Media.Application/Search/UnifiedSearchContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Search/UnifiedSearchService.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Search/SearchNavigationAdapter.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Search/SearchSubmissionCoordinator.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/SearchPageViewModel.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/SearchPage.xaml`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Shell/ShellPage.xaml`

Enter 或“搜索”被触发时，Shell 立即捕获当时的输入文本快照。随后等待页面导航和元数据 flush 期间，编辑框中后来键入的草稿不会替换这次提交；界面也不把输入框回写成已提交快照。空白快照在同一入口直接结束，不执行 flush 或切换页面。顶部入口与新增 `NavSearch` 菜单都经过同一个 `ISearchNavigationAdapter`：先取得 `IUiWriteGate` lease、flush 已注册元数据，再切换页面；拒绝或 flush 失败时保留原页面与导航选择。导航后续使用 lease 自带的 caller/shutdown linked token，不只使用原始 caller token；在途关闭会停止 flush/target 并返回 `ShuttingDown`。较新的页面选择会使尚未完成的菜单 search 导航和 Search 页结果/More 导航失效；adapter 与页面消费者在异步返回值后、提交选择或切换页面前均核对取消/currentness，迟到结果不能在页面切走后重新打开 Search 或改选旧目标。旧目标取消后的清理还必须同时匹配本请求 generation 和 stable ID；用户已经接管为新选择时，旧请求不得清掉新选择或其 inspector。

同一桌面适配器还实现独立的 `ISoftwareImportNavigationAdapter`，供“当前活动”的最近软件包导入结果使用。该入口不接受搜索结果分组或名称，只接收 `ImportOperationId` 与真实 `AssetId`；在已取得页面版本和 UI 写 lease 后重新核对当前 Host/空间中的精确 operation→package→active Software asset 链。导航 token 在进入 Library 选择前再次检查，刷新替换旧行或较新菜单会使旧目标调用为 0。该窄入口复用 Library 精确选择但保持普通 Search 结果、History 和其他页面导航合同不变，也不启动软件。

`IUnifiedSearchService.SubmitAsync(string? text, CancellationToken ct)` 保持原签名和
“文件名/显示名”范围，不接受空间 ID、数据库、路径或游标。需要音乐标签范围的调用方
必须显式使用 `IUnifiedSearchScopedService.SubmitScopedAsync(UnifiedSearchRequest, ct)`；
两个能力使用不同方法名，避免旧 `SubmitAsync(null, ct)` 重载歧义。未实现 scoped
能力的旧服务收到显式标签请求时由桌面明确报告“不支持”，不会降级为名称搜索后返回
成功。桌面只拒绝全空白输入，非空输入原文交给 Application；文本处理不属于 UI。
Application 先核对原始文本不超过 256 个 UTF-16 字符，拒绝非空白控制字符和不成对
代理项，然后只去掉首尾 Unicode 空白。内部重复 ASCII 空格、U+3000 和 NFD 序列均
原样保留；返回的 `QueryText` 是这一 boundary-trimmed 文本。

正式文件库和统一搜索的关键词入口有两个明确范围。默认“文件名/显示名”保持旧语义；
显式“名称和音乐标签”在相同名称匹配之外，仅让当前查询所选生命周期中的音频记录，
且已知非空的 `Title`、`Artist`、`Album`、`AlbumArtist` 参与同一 DB 查询（默认
生命周期为活动）。`Title` 仅接受 `FfprobeStreamTags`/`FfprobeFormatTags`，并在
SQLite 查询前拒绝 NUL、超过 2048 UTF-16 code units 或无效代理项；其他标签沿用
既有非空/来源规则。空标签、来源未知及非音频记录不因该范围被误匹配；同一资产命中多个字段仍只
返回一行并沿用既有筛选、生命周期、空间、排序和分页。搜索页显示一个可键盘操作的
“同时搜索歌曲标题、歌手、专辑和专辑艺术家标签”选项；改变选项不会自动提交或改动现有结果。只有从搜索页
显式按 Enter/“搜索”时才捕获该选项，其它页面的 Shell 搜索仍强制名称范围。结果记录
携带本次实际使用的 Library 范围，已提交结果和 More 导航使用该快照，不读取之后修改
的控件状态。旧 Shell/Home 调用和原有 `SubmitAsync(string?)` 继续只使用名称。

服务按 Library、Inbox、Authors、Series、Tags 五组顺序调用既有查询服务，默认每组最多返回 20 项，可配置上限为 100。`HasMore=true` 只表示达到输出上限，调用方应到对应页面继续筛选；搜索页不提供跨页游标，也不证明底层既有查询服务未完整物化匹配集。

正式文件库的默认 Active `All` 浏览、Archived/Removed 列表，以及 Active 且显式选择
媒体类型 `图片`、`视频`、`漫画`、`音频`、`软件` 或 `电子书` 的列表，使用
`ILibraryPagedQueryService`：
首批 64 条，页面显示“加载更多”时沿同一 Host 的分页实例继续追加。这里的
图片和非 Active 列表仍可对带限制的查询分页。其余 Active 基础类别在没有搜索文字、
作者/系列/标签、缺失项、收藏、阅读进度、显示名限制或保存视图的完整查询覆盖时分页；
这些类别带额外限制时使用完整查询。默认 Active `All` 或上述纯媒体
分页视图的显式 exact-ID 导航仍按需读取完整查询。分页接口缺失时回退到完整查询。
在筛选面板切换媒体类别后，列表从新类别第一项开始显示；该滚动操作保留空选择。
`ILibraryPagedQueryStore` 在 SQLite 过滤与既有排序之后执行有界
批次；`LibraryPagedQueryService` 只对该批次做现有生命周期/可用性投影，在
`ConfirmedMissing` 被排除时继续取下一批以填满请求页。游标以原始行位置推进，并绑定
规范化查询摘要与该消费者持有的不透明读取作用域；它不是跨空间身份、授权或数据库
快照。查询、Host/空间或读取作用域变化返回 `library.page_cursor_stale`，任何库活动或
未知并发变化都必须丢弃游标并从第一页重新开始。`HasMore` 只表示后续仍有可见项：填充
最后一页后会继续前瞻隐藏行，尾部只剩 `ConfirmedMissing` 时不产生空游标页。

加载更多只追加到现有集合，原行对象与选择身份保留。同查询刷新会重新读取至少原有已加载窗口，并继续读取到所有已选 ID 已出现或真正末页；因此第二批选择不会仅因首批不含该 ID 而丢失。查询、活动通知、写入、离页或换 Host 会使旧游标失效，迟到页不追加。真正取得刷新权时先废掉旧附页代次，但保留当前已发布窗口与游标直到新结果成功替换；被刷新门拒绝的自动刷新既不废代次也不打断正在读取的下一页。Ctrl+A 在分页视图同时捕获页面寿命、当前查询和结果发布代次，先读取剩余页，再紧邻 `SelectAll` 复核该票据；正常加载更多不使票据失效，跨查询、换 Host、离页或重叠刷新后的旧 continuation 不得对新列表误选。普通鼠标/键盘选择只更新当前窗口；音频显式“播放所选”时才按该点击的当前查询快照读取完整逻辑结果，不受当前已加载 64 条窗口限制，并保留 512 上限和选中后缀优先。慢查询返回后以及进入 session 串行命令门后、释放当前源或替换队列前都复核查询、读取代次、选择和页面寿命；迟到旧请求不得发布，已有队列的 Toggle/SMTC 操作仍沿原会话状态。

该核心的桌面消费者定向验证来自 `LibraryLifecyclePagingViewModelTests`：真实临时
SQLite 的 Archived 两页、默认 Active `All` 两页（首批只含一条音频、第二批再有音频）
与第二批选择刷新、保存视图保持完整查询、Active 图片筛选两页与第二批多选后刷新、
默认/图片跨页 exact-ID 导航、查询变化/离页时迟到页拒绝、刷新门拒绝不打断在途附页、
Ctrl+A 票据跨附页保持且刷新后失效，以及源 XAML/资源绑定。无额外限制的 Active
`图片`、`视频`、`漫画`、`音频`、`软件`、`电子书` 分页和带搜索等限制时回到完整
查询按各类别的规则验证。视频、漫画和软件的 SQLite 用例各用 65 个可见资产，
首尾同名，核对第二页资料栏的精确 ID 和文件名。音频的显式“播放所选”会按同一完整查询构造可用队列，而不是只播放
当前窗口。该结果不是
正式四生产发布、B0 基线或桌面视觉验收。
`LibraryViewModel.ReloadCoreAsync` 仍会执行全库失效记录探测，因此不能把本核心称为
整个首屏已提速。

分页 SQL 保持既有文件库全量查询的 `NOCASE` 实际文件名 + `Id` 决胜顺序；统一搜索仍使用其自身的 `OrdinalIgnoreCase`/`Ordinal` + `Id` 语义。两者是不同消费者，不能用一处排序证据替代另一处，也不宣称任意 Unicode 排序等价。

搜索页显示 Application 返回的 `QueryText` 和本次已提交的 Library 搜索范围。
“同时搜索歌曲标题、歌手、专辑和专辑艺术家标签”只影响下一次显式提交；默认入口
仍是 `Names`。库结果若携带已知 Song title，会在显示名和实际名称之外单独显示
“歌曲标题”，不替换两者，也不按文件名猜测。
`HasMore=true` 分组提供“打开对应页面查看更多”的操作，并把同一 `QueryText` 交给
Library、Inbox 或对应 Taxonomy kind；Library 分组同时传递同一提交快照中的
`LibrarySearchScope`。生产导航适配器通过独立的
`IScopedSearchNavigationAdapter.OpenGroupWithLibrarySearchScopeAsync` 消费该范围；
旧适配器不支持时明确提示，不通过旧 More 调用假装完成标签范围导航。UI 不重新 trim、
不折叠内部空白、不做 FormC。

Application 测试覆盖旧 `SubmitAsync` 的 Names 兼容、显式标签请求、旧服务不支持与取消/五组合同，主要使用 fake query/Task，不执行真实 Host。SQLite 集成测试把真实 `EfLibraryQueryStore` 与生产 `LibraryQueryService`/`UnifiedSearchService` 组合，验证默认名称范围不返回只命中标签的音频、显式 `NamesAndMusicTags` 才返回，并覆盖 literal 全角空白（U+3000）、Song title 长度/NUL/UTF-16 边界，以及两个显式 SQLite 路径的 Host/ServiceProvider 不串用。这些测试不覆盖内部双空格、NFD、其它数据库 Provider、真实 IHost 启动/生产空间激活或 UI，也不能替代完整搜索验收。

结果状态区分 `Completed`、`PartiallyFailed` 和 `Failed`。失败或未请求的分组不使用 `HasMore=false` 冒充成功空结果；桌面页显示失败分组和稳定错误码，同时保留其它成功分组。Library 分组保留既有 `ConfirmedMissing` 排除规则。“当前可列出”不等于文件当前可访问，界面说明不把列表可用性提升为打开权限或文件存在证明。

搜索页在点击前分别显示业务显示名、实际名称、媒体类型/状态和明确定位动作。正式文件库的普通文件显示实际文件名，漫画图片目录显示实际目录名，软件包只标为“软件包”并显示其登记名称，不把目录或包冒充单文件；入口类型缺失或未知时使用中性的“实际名称”。待入库项显示实际名称、媒体类型和状态；词表项显示词条类型与引用数，不显示或不朗读实际文件名。实际名称只投影既有 `ActualFilename` 的叶名，不显示绝对路径、内部路径或令牌；媒体条目缺失时明确显示未记录。长名称在窄窗中换行，可访问名称同时包含分组、实际名称、状态和动作。结果行只定位到对应页面并选中该稳定身份，不自动播放、执行、读取文件或开始软件。

Authors、Series、Tags 词条结果还提供独立的可键盘操作按钮“查看关联文件”（英文 “View linked files”）；该按钮的 UIA 名称同时包含词条类型与显示名，并与结果行原有的“在词表中定位”点击分开。查看关联文件只接受与该分组一致的非空 `TaxonomyKind` 与 `Id`：在取得 `IUiWriteGate` lease 并完成已注册元数据编辑器的 flush 后，导航适配器通过当前 Host 的 `ITaxonomyLookup.ValidateReferencesAsync` 复核精确 `(TaxonomyKind, Id)`，缺失或类型不符返回 `TargetMissing` 且不切换页面、不应用任何正式库筛选。复核通过后，它走 `LibraryViewModel.OpenTaxonomyListingAsync` 的单一筛选提交/导航路径：清空旧搜索文本、媒体类型、缺失项、显示名称、阅读进度、收藏和音乐标签范围限制，限定当前活动正式库，仅按精确 `authorIds`、`seriesId` 或 `tagIds` 过滤并保留当前排序；随后经同一页内重载与选择门提交。活动筛选芯片保留已复核词条的真实显示名并可由原有清除操作移除；没有匹配文件时如实显示 0 件，不回退为全库。旧结果行、类型不匹配、已删除词条、换 Host、取消或较新页面导航都不能提交该筛选或打开全库；重复点击仍受页面导航代次、取消与过滤/选择 generation 约束。

每个结果使用稳定的 `(Group, Id)` 身份。正式文件库结果可携带元数据版本、媒体类型和可用性；待入库结果携带状态；词表结果携带 `TaxonomyKind` 和引用数。打开结果时：

1. 先取得共享 `IUiWriteGate` lease；
2. 等待所有已注册元数据编辑器完成 flush，失败即停止导航；
3. 普通结果打开在同类结果要求的 exact Group/Id/TaxonomyKind 下重置会遮挡目标的本地搜索、状态、类型、阅读进度或引用筛选；正式文件库两入口均把阅读进度显式设为 `All`；“查看关联文件”按上段单独复核同空间真实词条种类与 ID 后，只发布精确词条筛选并清除与该项无关的正式库过滤；
4. 重新加载对应页面，按稳定 ID 定位并调用该页现有选择逻辑；
5. 只有目标/词条仍存在、条件实际生效且完成相应页面处理后，才切换到 `library`、`inbox` 或 `taxonomy` 页面。

正式文件库精确导航成功时，除资料栏外还必须同步真实 `LibraryGrid.SelectedItems`，不能只更新 VM 或绘制自定义颜色。`LibraryViewModel.OpenSearchTargetSelectionAsync` 在精确 `AssetId` 已选中且 Inspector 完成后返回同时绑定本次 `searchTargetGeneration` 与选择代次的程序化选择票据；生产 `SearchTargetSelection` 直接绑定该方法，而 `OpenSearchTargetAsync` 只是丢弃票据的布尔封装。adapter 只在页面切换真正提交后发布票据，搜索被新页面选择取代时不发布可重放的旧票。若未提交定位实际改写了 VM 选择，这一写入也带有该次选择代次，adapter 仅在该代次、单选身份和当前 Inspector 选择仍一致时回退；导航开始前已存在的同一选择不会被清除，之后的改选、同 ID 重选、多选、清空或新选择代次也不会被旧请求撤销。页面重新从当前 `Items` 按 ID 取对象并设为唯一 `SelectedItems`，选后及每次 `ScrollIntoView` 前都按引用核对集合仍持有同一当前行对象；布局后若行实例已换则停止使用旧对象。页面只把该行滚入可见区域，不调用 Focus、不开始播放、不改队列或进度。同结构 `LoadAsync` 即使递增 reload 代次也不会令合法首进票据失效；旧空网格 replay 在该票据有效时被抑制。票据成功投影后只消费一次，后续刷新或离页重入仍沿既有 ID 恢复选中状态，但不会因同一次导航再次自动滚动。行对象被刷新替换时，同步动作使用替换后当前集合中的对象，而不是缓存的旧卡片实例。

本页正式文件库导航在查询后、定位后、选择前及选择后都同时复核同一 filter intent 与原有 search/selection generation。外部入口先以 filter generation + search target generation 保护前置 Load；Load 自身 reconcile 可改变 page selection generation，但只有同一 search target owner 仍成立时才把捕获的 filter intent 重绑到当前 selection epoch，真实用户换选会先改变 search target generation 并中止导航。普通 stale 返回与取消补偿共用同一 ownership 入口：必须同时仍拥有 filter intent、search target generation 和对应 selected-id selection，任何一项已被新 filter/Saved View/用户选择接管时旧请求都不得 ClearSelection。受控的列表重载把同一组合 guard 传入 reload 内核，在查询、thumbnail/构卡返回后以及发布 grid、missing、selected details 和最终 loaded query 前再次复核；内部结果区分 Completed 的 Changed/NoChange 与 Skipped/Superseded，不能以内容变化 bool 代替当前性或完成事实。selected-details 的 Completed/Superseded/Failed 也向 ReloadCore 传播，normal return 不再把 current failure 写成 Completed。已有卡片的新 DTO/thumbnail 在构卡阶段只暂存，资格通过后才同步更新复用对象。文件库页卸载会在首个等待式 drain 前同步使当前 filter intent 失效，因此尚未观察页面取消 token 的迟到导航也不能继续提交。

搜索导航触发的 Inspector load/reset 同样消费 ComicReader 的 release/load bool：ComicReader 在 operation gate 后先复核调用方 token/intent，过时请求不会开始新的 close/清图；新预览 lease 在 acquire 和 missing-dispose 后复核 token/currentness，最终 Preview/PreviewReadLease 与 AssetId/title 只在同一最后检查后同步发布，失败路径释放本调用尚未发表的 lease。旧 request 不写新详情/selection。reader reset 或漫画 load 未确认时导航返回失败，不切换页面或显示 Opened；普通 NotFound/能力不可用原有详情显示不因此变成导航失败。

“打开列表查看更多”入口保持原 `Task` 签名；筛选候选已失效或未实际提交时以一般导航异常结束，由既有 adapter 映射为 `Failed`，不会正常返回 `Opened`。linked cancellation 仍沿现有取消路径传播。

目标已消失时返回稳定 `TargetMissing`，不切换页面；关闭中的 UI 写入入口返回 `ShuttingDown`；flush、查询或选择失败返回稳定错误码。搜索适配器不直接读写数据库、不拼路径或 SpaceId，也不播放媒体、移动/删除文件或直接写元数据。

部分分组失败、全部失败或查询服务发生异常时，搜索页提供“按原条件重试”。可继续查看同一批成功分组。重试使用上次提交时的原始文本与正式库范围，重新查询全部分组。更改输入框草稿或音乐标签勾选不会改变重试条件，重试也不回写草稿。要使用新条件，请按 Enter 或点顶部“搜索”。

重试仍先通过原有资料保存和导航检查。等待期间不能重复重试。保存失败时，保留原搜索结果，修正保存问题后可再次重试。查询成功（含没有匹配项）、空白、无效输入或旧服务不支持请求范围时不提供重试。更新的搜索会使旧操作失效。空间连接变更时清空旧结果和重试条件。

统一搜索在发起导航时记录当前空间的连接状态代次。等待导航、保存资料或打开目标期间，如果连接离开就绪状态，即使随后已重新就绪，旧请求也不能继续切页或提交原搜索词。遇到空间连接已变化的提示时，请核对当前空间并重新搜索。

连续提交由 `SearchPageViewModel` 的 generation 和 linked cancellation 管理。较旧的查询即使晚返回，也不能覆盖较新的已提交内容。新提交开始后，旧结果行与旧分组的发布代次立即失效；`OpenResultAsync`、`OpenRelatedFilesAsync` 与 `OpenMoreAsync` 在启动新导航前同时复核当前 Host 绑定代次、发布代次和集合中的实际对象身份，因此两批结构相等的结果也不能让旧行或旧 More 抢走新搜索。用户在第二查询已开始时触发旧控件事件只会静默退出：它不改当前状态文本、不取消第二查询 token，也不启动导航。换 Host、目标失效、取消或导航被更新页面选择取代时，迟到返回和普通异常同样不能覆盖新状态。搜索页支持结果浏览、打开与显式重试，收藏和保存视图在正式文件库操作。

桌面自动化使用稳定 ID `NavSearch`、`ShellSearchBox`、`ShellSearchSubmit`、`SearchPageRoot`、`SearchPageHeading`、`SearchPageSubmittedQuery`、`SearchPageStatus`、`SearchPageRetry` 和 `SearchPageResults`。Shell 搜索框的 `KeyDown`、搜索按钮的 `Click`、普通结果按钮的 `Click` 及词条结果独立“查看关联文件”按钮的 `Click` 是显式事件接线；搜索页不因文本变化自动提交。

## 正式文件库电子书书签全空间查找

正式文件库的主内容工具栏提供常驻的“电子书书签”切换按钮（`LibraryEBookBookmarkSearchToggleButton`），不依赖当前是否选中了电子书；选中使用中的电子书时，资料栏还保留同一状态的便捷切换按钮（`LibraryEBookBookmarkSearchInspectorToggleButton`）。两者展开的是资料面板中的同一个搜索面板（`LibraryEBookBookmarkSearchPanel`），共享同一个 singleton `EBookBookmarkSearchViewModel`、查询文本、结果、分页、预览和请求状态，不复制第二套搜索控件。展开、查阅、分页、预览、清除或收起只改变该搜索面板；不会选中正式库行、改动已应用筛选或读写阅读进度。窄布局下从主工具栏展开时使用现有响应式资料抽屉承载该面板；窗口从宽布局切到窄布局且面板仍展开时会打开抽屉保持可见，关闭抽屉会收起并重置搜索。

搜索始终作用于当前 Host 的当前空间，不沿用资料栏原先“必须先选中电子书”的限制：没有选中项、选中非电子书或当前库筛选/搜索没有电子书时仍可展开并提交关键词查询。它列出当前空间内使用中的单文件 PDF/EPUB 有效书签；查询、分页游标、结果替换、选文预览读取和取消沿用 `IEBookReaderBookmarkSearch`/`EBookBookmarkSearchViewModel` 的现有合同。查询变化、清除、收起、页面卸载或当前空间上下文失效时取消在途读取并使旧结果过期，迟到响应不发布。

打开命中不是按书名、页号、当前筛选首项或可见列表索引猜测。页面先把正式库选择投影为 `EBookBookmarkSearchLibraryContext`（选择数、唯一单选 `AssetId`、用户选择代次），并由 `EBookBookmarkSearchViewModel` 持有打开请求；空选和单选均可作为起点，多选上下文明确拒绝并提示先取消多选，不自动清选或吞掉批处理状态。请求在调用目标前用确切 `(AssetId, BookmarkId)` 再次查询书签并核对源长度、SHA-256、格式、位置与已存选文；随后 `LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync` 复用 `LibraryViewModel.OpenSearchTargetSelectionAsync`，走原有的元数据 flush、必要筛选切换、完整活动库查询与目标行真选中，并在同步正式库网格后核对网格、选择集、`SelectedItem` 与资料 `AssetId` 一致。之后才进入原 `OpenSelectedEBookReaderAsync`/`OpenAtBookmarkAsync` 的阅读入口和进度语义。

用户在打开请求期间改选、清空或完成同 ID 的 A→B→A 选择变化会推进用户选择代次并使旧请求失效；迟到命中、筛选/查询变化、取消、关闭页面、重入点击或不一致的行/资料上下文都不能续写选择或打开旧目标。同一打开请求若仍在有效状态，重复点击不会启动第二次选择或阅读器打开。该流程不新增 schema、存储写入、依赖或全局搜索入口。

## 验证边界

自动测试覆盖统一搜索的适配器、页面 ViewModel、筛选、真实 SQLite 查询、分页与选择保持、导航写入门、搜索面板状态及 UIA 契约。作者、系列、标签词条按真实种类和 ID 核对；同名词条、缺失/类型不符、空 ID、未知种类、旧搜索与无关筛选、取消、换 Host、迟到结果和较新导航都在定向测试范围内。正式库电子书书签查找另有 `EBookBookmarkSearchViewModel`、目标选择同步和阅读入口相关测试，覆盖空选/非电子书、精确 `(AssetId, BookmarkId)` 重核、多选拒绝、用户改选/清空/同 ID A→B→A、迟到与关闭。

这些测试只证明其受控调用层。真实 WinUI 窗口、真实 UIA 操作、生产 Host、W1/managed 激活、跨空间行为与完整人工流程仍需分别执行受控验证，不能用 fake 或 SQLite 通过替代 GUI 验收。运行入口见[测试与验证](testing.md)，新运行使用全新本地结果叶；本仓库不随 clone 提供本地运行记录。
