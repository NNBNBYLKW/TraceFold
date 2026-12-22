# 音乐库与播放接缝

当前音乐支持以现有库和空间会话为边界。以下内容同时记录源码契约和已执行的验证范围；一次定向运行只证明其明确覆盖，分类、元数据解析、持久 schema、fake 测试或单个 adapter 结果都不代表完整播放闭环。

## 分类与分组

- `MediaKind.Audio` 追加为枚举值 `3`；现有 `Image=0`、`Video=1`、`Comic=2` 保持不变。
- `LibraryMediaFilter.Audio` 追加为枚举值 `4`；原筛选值不变，数据库仍以文本 `audio` 保存媒体类型。
- 直接音乐扩展名为 `.mp3`、`.flac`、`.wav`、`.m4a`。
- `Mp4M4aGroupingRule` 的优先级 `100` 仍高于直接媒体规则。同名 `.mp4` + `.m4a` 先形成处理组；只有未被配对规则认领的 `.m4a` 才作为独立音乐项。
- 媒体类型文本只表达分类，不证明文件可解码。M4A 的 AAC/ALAC 和其他容器内的实际 codec 由真实 ffprobe/播放运行时确认。

## ffprobe 元数据

`MediaProbeResult.AudioMetadata` 可携带第一个 audio stream 的真实观测：

- 嵌入标签：title、album、album artist、artist、track、disc、date/year。
- 第一音频流的测量值：stream duration、bitrate、codec name、sample rate、channels。container/format 的 total bitrate 或 duration 不混作音频流事实；缺失即 `null`。
- stream tags 优先于 format tags；每个保留标签记录 `FfprobeStreamTags` 或 `FfprobeFormatTags` 来源。
- 只读取第一个 audio stream；Title 缺失时使用同一容器的 title，但不会用第二个音轨或文件名代填。Title 独立 trim，拒绝 NUL、未配对 UTF-16 代理项和超过 2048 UTF-16 code units 的值；无效 stream title 可回退到有效 format title。
- 缺失值保持 `null`，不从文件名、用户元数据或其他容器猜测。嵌入式标签、文件属性和 TraceFold 用户元数据是不同层次，不互相覆盖。

正式文件库的音频资料栏只读显示当前选中的活动音轨的 Song title、Artist、Album、
Album artist、Track、Disc 和 Year。值直接取自既有一次 details 读取返回的
`AudioTechnicalMetadata`；`02/12`、`1/2` 等原始标签文本不再格式化，缺失字段显示
本地化“未知”。空选、非 Audio、已归档/已移除、筛选或来源变化以及迟到的旧详情
不会把上一音轨的标签带到新选择。该显示不新增 ffprobe、播放、SMTC、磁盘或数据库
写入路径。

`NamesAndMusicTags` 范围除实际文件名、显示名、已有 Artist/Album/AlbumArtist 外，
还把两个已知来源且通过上述 Title 边界校验的非空 Song title 纳入 SQLite 查询。
Title 只投影资料和搜索命中；用户显示名、实际文件名、队列、SMTC 与默认 `Names`
范围保持原合同。查询在数据库侧命中并以 AssetId 去重，不会为每行重读标签；返回行
可显示真实 Song title，便于识别显示名相同的文件。

## 专辑曲序排序

- 正式文件库新增显式的“专辑曲序（音频）”排序，原默认排序及既有保存视图不变。
  选择的排序方向和字段以现有字符串偏好持久化，数据库媒体类型或保存视图 schema
  不因此迁移。
- 只有可信、非空的 Album 与 Album artist 才形成一个可排序专辑；未知 album 或
  album artist 的条目不会因 `null` 相同而被拼成同一专辑。
- Disc、Track 只接受完整正十进制整数或“正十进制整数/正十进制整数”，例如
  2、10、02/12、2/12。`2oops`、`2/garbage`、0 和超出 Int64 的文本均按未知处理，
  不从文件名补值。
- 已知专辑内先按 Disc、再按 Track 数值比较；升降序作用于专辑组及碟/曲编号。
  未知碟/曲始终排在已知值之后，再用不区分大小写的实际文件名和稳定 AssetId
  排序。全量查询和分页共用同一 SQLite 排序；显式播放当前列表沿用该查询顺序和
  既有 512 项队列窗口，不为排序重新探测文件或读取标签。

从正式库播放当前列表或专辑时，目标取自点击时选中的活动、可用音轨。播放器尚未就绪、查询结果尚未返回或队列还在等候写入时换选，旧请求不能改用新选项。替换队列和开始播放各自检查请求。只有本次写入的队列修订和当前条目仍匹配，才会从该条目发起播放。若保存过程中选择或队列改变，已完成的队列更新保留，旧请求不再启动播放。请核对当前曲目后重新点击。查询发现所选音轨已失效时不替换原队列。音源打开失败时按实际错误提示，已写入的队列不会因此回滚。

## 从当前音轨播放或追加专辑

- 当前音轨同时具有可信非空 Album 与 Album artist 时，资料栏的“播放专辑”从当前
  所选音轨开始播放该专辑。查询使用当前空间 SQLite 中 album/origin、album artist/
  origin、Audio 类型和 Active 生命周期条件，在数据库侧先缩小到同一专辑，再复用
  同一数值 Disc/Track 顺序；不同 Album artist 的同名专辑不会混入，未知来源、缺失
  标签、未选中曲目或失效 source 等情形不会伪造专辑身份。
- 每次显式点击都重新查询当前空间数据库，因此首次操作带入的同专辑条目在第二次
  点击仍可找到；移除资产或修改可信标签后的下一次点击会看到实际新结果或明确失败。
  普通“播放当前列表”仍保留当前筛选和排序，专辑查询不替换该列表查询，也不把专辑
  队列写回普通列表顺序。
- 查询或身份核对失败发生在替换队列之前，既有播放队列保持不变；成功时
  队列仍受现有 512 项上限和选中曲目窗口规则约束，并从当前音轨开始播放。该入口只
  读取已入库元数据，不重新探测文件标签，也不改变 metadata 或数据库 schema。
- 资料栏另提供独立的“将专辑加入当前队列”。它使用同一完整专辑查询与身份规则，但
  只把当前可用、同一可信 Album/Album artist 的音轨按 Disc/Track 和稳定次序追加到
  当前队列尾部；既有 entry identity 去重，不把当前可见搜索页当作完整专辑。原当前
  曲目、播放/暂停状态、位置、可见顺序和随机播放顺序保持不变，不调用 Play、不 seek，
  也不打开新 source；空队列只建立暂停的专辑首项。
- 追加前在播放会话内再次核对选择、当前分页查询和播放器状态。查询或等待写入期间换选、
  分页查询失效、关闭播放器或取消操作，尚未提交的请求不会加入队列。所选音轨已归档时
  整批拒绝，其他已归档成员会被排除。已加入队列后才开始关闭时，保留已接纳的写入，
  不再向旧窗口显示新增数量。
  整批追加会超过 512 项时整批拒绝并保留原队列，不做部分追加。
- 追加成功但队列保存为 Failed/Conflict 时，状态区同时保留本次新增数量和未保存提示；
  再次追加已全部在队列中的专辑只报告无需新增，不把保存状态伪造成新的成功。专辑查询、
  可用性过滤、身份变化和持久化结果都有纯 fake 的 App/Desktop 定向回归；这些结果不
  替代真实 Windows 媒体、正式 Host/SQLite 或 GUI 人验。


## 持久化

- `audio_metadata` 以 `media_asset_id` 一对一关联现有 `media_assets`，仅保存已存在 asset 的实际技术元数据。
- `title` 为增量可空字段，`title_origin` 为非空枚举并在迁移及 EF sentinel 中默认 `unknown`；旧行和省略新列的旧式 INSERT 不会被当作已知标题。两个正式写入接缝分别处理单行 metadata store 与 ingest/replacement 原子提交，probe 缺失或无效标题会清空旧标题事实而不改用户 metadata。
- 迁移不扫描或重新探测既有媒体；旧库中的既有行在再次经正式 ingest/replacement 或 metadata 写入更新前保持无标题，不按文件名补值。
- `IAudioMetadataStore.SaveAsync` 同时要求 asset id、预期 `MetadataVersion` 和 metadata；asset 缺失或版本冲突时不写入，调用方不提供路径或数据库授权。
- `audio_session_state` 是 selected DB 内的单行状态表：固定 `id=1`、单调 `revision`、bounded `payload_json`、更新时间。
- queue/progress 的序列化与 CAS 由音乐持久合同和 Infrastructure store 负责；表结构由 Persistence owner 维护。快照不得把 live writer session、epoch 或 source-access lease 当成恢复授权。
- Ended 的完成证据与可测量 Position 分开处理。只有 observation 的 playbackId 对应当前 playback generation、当前队列 entry 的 asset/`MetadataVersion` 与 live source version 一致且 session 未 closing/closed 时，才可更新该 entry 的 progress。若观察到的 Position 合法，则写入新的 measured progress；若 Ended 时 Position 缺失或越界，session 保留位置为未知，仅在已存在同 source version 的合法旧 progress 时把该记录的 `Completed` 置为 true 并标记 dirty，保留原测得 position/duration；没有旧合法记录时不创建 progress。该路径不会把未知位置伪造成 0、末尾、raw 异常值或其他数值，也不会让 stale playbackId、不同 entry/source 或 closing session 完成另一条记录。此前不含本卡新增 transport cases 的 `AudioPlaybackSessionTests` 快照曾以纯 fake 实际通过 `32/32` cases（28 methods，0 extra），覆盖 unknown-Ended 后重开、RepeatOne，以及 current-generation/entry/source 与 closing 三组 guard。当前源码重编后，本次重跑七个 transport ticket/admission/endpoint/close cases 并 `7/7` 通过；其余用例未在本次重跑，旧 `32/32` 仅保留为历史绑定。该结果验证 App 防御语义，不解释或修正 Native 原始位置异常，也不关闭真实 Host、GUI、SMTC 或完整播放链缺口。
- 普通 Audio ingest 在 target file commit 后、asset/ledger database commit 前，对 committed target 做 probe 前后 source identity 复核。SHA、长度或版本无法确认时不得进入 asset commit，并保留可恢复或 Blocked 的事实；probe 自身失败时仍必须执行 post-verify，只有身份仍一致才把 technical metadata 置为 Unknown 并继续普通 file ingest，不造 tags。
- Audio technical metadata 通过 `CommitAssetWithAudioMetadataAsync` 与 `media_assets`、operation 和 inbox 完成状态在同一 SQLite transaction 写入，不使用 commit 后独立的 `IAudioMetadataStore.SaveAsync` 造成额外 `MetadataVersion` 递增。非 Audio operation，或 registered replacement 的旧 asset 非 Audio，必须在改动前拒绝 Audio 技术 metadata。replacement 成功且有新事实时更新旧技术事实；probe 为 Unknown 时以空 metadata 清除旧技术事实，用户 metadata 保持不变。`FileCommitted` 崩溃恢复复用同一 probe/提交入口。
- Infrastructure 组合根只注册一个 `IAudioSourceAccessFactory` 单例；queue/progress store factory 从同一接口取得该宿主实例，不得创建第二个 provider 或同时注册 concrete/alias 两个可释放实例。
- 新空间恢复在目标 managed lease 完成初始化前运行 `AudioRestoreTargetRebinder`，但 rebind 与最终数据库 hash/length 全部成功并形成 applied 候选后才提交 Ready。可信 target binding 来自该 live lease，source 身份来自已核验的 restore provenance；目标 asset/version 映射在同库 SQLite transaction 内读取，并先用 `length(CAST(payload_json AS BLOB))` 限制 payload。`AudioRestoreMetadata.Rebind` 只负责纯元数据重映射，成功 payload 以 target binding 编码并 CAS `revision + 1`；缺失或变化的内容分别保持 `RestoreUnmapped`/`RestoreSourceChanged`，超限、非文本或未知 payload 不静默改 key。含原件的真实 selected-originals 用例已完成一次：备份到不同 Root B、目标 rebind、复制内容哈希、真实只读打开、旧 key 拒绝及 paused 状态（fake playback adapter）均纳入覆盖；这不证明完整 D1、生产播放器或其他恢复路径。

## 缺失音频记录重新关联

- 正式库已确认缺失的单文件 `Audio` 记录只能在当前同根、直接子项、同扩展的匹配候选上执行显式重新关联；Audio allowlist 复用 `DirectMediaGroupingRule.AudioExtensions`（`.wav`、`.mp3`、`.flac`、`.m4a`），比较提议与提交使用同一 `LibraryMissingRecordReassociationPolicy`。混合类型、非 Audio 误标文件、跨扩展、候选内容已变更、目标数据库路径已占用、旧路径重新出现、陈旧版本或活动生命周期占用均在提交前拒绝，且不修改路径、版本、回执或音频队列状态；比较命中本身不授权写入。
- 成功时只更新 `media_assets` 的 `ActualFilename`、`RelativePath`、`NormalizedRelativePath` 和递增一次的 `MetadataVersion`，稳定 `AssetId`、用户显示名、作者/系列/标签、`audio_metadata` 中已登记的内嵌标题、专辑/艺人、曲序标签、来源及技术测量值保持不变。既有同名资产的另一个 `AssetId`、队列条目和进度不因此改变。使用相同 `OperationId` 重放完全相同的请求只返回同一关联回执与版本，不再次递增版本或产生第二条回执。
- 已存在且已恢复为暂停的音频会话/队列在重关联前不要求打开文件。重关联使当前队列条目的旧 `ExpectedMetadataVersion` 过期后，首次继续播放走既有队列专用同内容 rebind：真实 `AudioSourceAccessFactory` 只按新路径打开候选文件，核对稳定 `AssetId`、严格增大的 metadata version、相同 SHA-256 与长度、可读可定位的只读 stream，并由真实 `AudioPlaybackSession` 把当前 `EntryId` 的引用和该条目的已保存 progress 来源版本更新到新版本；其余条目、完整队列顺序、`CurrentEntryId`、`PlaybackOrder`、`QueueRevision`、播放/暂停语义及已保存的 position/duration/completed 不丢失、不串到同名条目，恢复位置继续传给播放 adapter。内容不匹配、缺少同源保存进度或版本未增长时继续拒绝，不静默改绑。
- 持有实际音频 source lease 时，`LibraryLifecycleContentUseRegistry` 的 `AudioPlayer` 使用阻断同一资产/路径的新重新关联，返回 `ActiveOperation`，不改变数据库行、版本、回执或 live session。关闭并重新取得宿主租约、创建新的 source access、queue store 与会话后，SQLite 中已保存的队列和 rebind 后版本可重新加载为暂停；再次显式播放按新路径解析并继续保存的起播位置。旧物理路径保持缺失，不回流为可播放路径；旧路径重新出现只会阻断新的重新关联。
- 定向回归 `LibraryMissingRecordReassociationAudioSQLiteTests` 使用独立合成的真实 SQLite（迁移、事务与 `audio_session_state`）、真实 `EfLibraryMissingRecordStore`/`LibraryMissingRecordReassociationService`、`CurrentHostLibraryLifecycleGrantFactory`/内容使用登记、`AudioSourceAccessFactory`/`AudioQueueProgressStoreFactory`、`AudioSessionHub`/`AudioPlaybackSession` 以及 `LibraryQueryService` 的详情、搜索和队列标签读取链。播放 adapter 是记录 source 版本、恢复位置与真实读取字节的定向替身，用于证明 consumer 真正打开并约束了 source；它不启动 Windows MediaPlayer、系统音频设备或真实桌面 GUI，因此不等于实际听音、真实 Host 前台操作或最终发布验收。

## 功能与验证边界

- Desktop 已提供生产播放 adapter 与常驻 mini-player；音乐库选中项可把当前 Audio 列表和所选曲目交给 App playback session。App session 的 queue 是唯一播放列表权威，Desktop 不建立第二份 playlist；位置、时长、播放状态、失败和 seek 结果均来自 session/runtime 的实测 observation。
- 队列再次选择旧条目时，默认仍以该条目的 `MetadataVersion` 执行严格 CAS。只有此前的实测 progress 已保存同一 asset 的真实 SHA-256 与长度、当前数据库行的内容身份完全相同且 metadata version 严格增大时，session 才通过队列专用接缝重新打开内容；确认 readable/seekable stream 和当前 row 后，在原有 command gate 内一次提交该 entry 的引用与同一 progress 的来源版本，其他 entry、手动顺序和测得 Position/Duration/Completed 不变。已完成条目从 0 重新播放，未完成条目继续原位置；Prepare 失败/取消后仍保留可供重试的同内容位置。缺少先前内容证据、内容 SHA/长度变化、版本未增长、asset 不活跃或空间/lease 不匹配仍以 `SourceChanged`/权威失败拒绝。重复提交相同的 taxonomy 选择也不再把 metadata editor 标脏或安排一次无变化的版本写入。
- 当可见 Audio 列表超过 App 的 `512` 项安全上限时，Desktop 按原有顺序构建包含所选曲目的连续 `512` 项窗口：先保留所选项及其后曲目，尾部不足时由前面曲目补齐；状态区明确显示窗口数、可见总数与容量。不会放宽 App 上限、静默丢弃所选曲目或另建队列。
- mini-player 提供播放/暂停、上一首、下一首、seek、队列选择/上移/下移/移到队首/移到队尾/移除、清空播放队列、repeat 和 shuffle。四个移动按钮只处理本播放器当前显示的行。上移、下移只跨过相邻的一首，并提示移动后的位置。移到队首、队尾保留其余条目的相对次序。在会话串行门内按点击时的 `QueueRevision` 与 `EntryId` 定位，等待期间播放器封存或队列变化就停止，保留较新的编辑。队列已变化时可核对后重试。已在该边界时无 revision/持久化写入；成功移动不打开、替换、重开或重新定位当前 source，也不改变播放/暂停、位置或进度。随机播放时只改变可见基础队列，当前随机 playback order 保持不变并在界面说明。清空只在已存在、非空、未 closing/closed 的当前空间 session 上可执行；调用 `SetQueueAsync` 时传入提交前检查，等到会话可以写入时重新核对原播放器、点击时的队列修订和当前条目。等待期间若队列变化，保留新队列并提示核对后重试。清空不通过 provider 新建会话、不打开 source 或开始播放。无 provider 或当前曲目不可用于播放/跳转/repeat/shuffle 时，这些 transport 控件保持禁用并以双语状态说明原因；清空使用独立的 session 条件，`Blocked` 等不可播放队列仍可清空。
- 点队列行选曲时，播放器会核对显示的行、会话、队列修订、曲目和元数据版本。旧列表即使与新曲目共用条目 ID，也不会触发切歌。正在播放时选曲会继续播放，暂停时选曲只更新当前项。普通行可重新选择当前曲目。音源恢复后，如果播放按钮仍禁用，先重新点当前行，再按播放。
- 每个队列行另有独立的“在正式库中显示”动作，不要求该行是当前曲目。点击时只接受该 VM 当前 `QueueRows` 集合中的实际行实例，并再次核对当前 session、空间 binding、稳定 `EntryId`、`AssetId` 与 `QueueRevision`；两个同时存活的播放器或同一 VM 重建前后具有相同 ID 的旧行不能互相借用。导航复用正式库既有 exact-asset 入口，不播放、不换当前曲目、不 seek、不改队列顺序、当前项、暂停状态或进度；队列行元数据刷新后产生的新行仍可按相同 entry 身份定位，而已经移除、替换、换空间或关闭的旧请求只会返回 `Superseded`。
- 正式库音频资料栏提供“追加到当前队列”。它只追加当前选中的活动、可用音轨；已存在
  的 entry identity 为无操作并明确提示，不创建重复项。追加在当前 session command gate
  内再次核对选中的 asset/version，将新条目接在原可见队列和原 playback order 末尾，
  不打开新 source、不 seek/play/pause、不替换当前曲目或位置；队列为空时才建立暂停的
  首项。完整队列仍受 512 项上限，失败保留原队列和当前播放。
- 单曲追加和“下一首播放”都要求当前资料与可见音轨的资产和版本一致，且音轨处于活动和可用状态。
  操作等待期间换选、刷新为其他版本、取消或关闭播放器时，旧请求不能修改队列。
  插播还会核对点击时的队列修订和当前条目 ID。选曲或队列失效时，界面提示核对后重试，
  由用户重新发起。操作反馈在播放进度刷新时保留，换选或切换队列版本后不再沿用。
  队列已在内存更新但保存冲突或失败时，结果会同时说明保存问题。
- 正式文件库多选批量栏提供独立的“追加到播放队列”命令，只在当前选择至少两项、且
  每项都是当前 Active 生命周期且明确可用的 Audio 时启用。混选、不可用或数据变更
  不会部分写入；批量编辑和取消选择保持原语义。命令只取当前查询在界面中的确切已选
  行（包括跨已加载分页的确切所选），按列表顺序而不是点击顺序生成一个原子批次，
  不包含未选的分页项目、整张专辑或所有搜索结果，也不执行文件扫描、源打开或逐项
  N+1 查询。
- 批次沿用每项稳定 `EntryId`（当前为 AssetId）与精确 `AssetId + MetadataVersion`。
  session 命令串行门在存储加载后、真正写入前同时复核活动页面、查询、选择与刷新代次、
  音频资料快照及选中版本；同数换选、刷新、相关元数据活动、离页或关闭都会使旧请求
  无写入且不发布迟到成功。既有队列条目保持位置、身份和元数据，只把批次中尚未存在
  的身份按顺序接到末尾；容量 512 按去重后的整批实际新增量判定，超限整批拒绝且不做
  部分追加。全部重复不增加 `QueueRevision` 或触发保存；空队列仍只建立暂停首项，
  不自动播放，也不改变既有播放/暂停、位置、随机顺序或当前来源。
- 批量栏状态区明确区分实际新增、跳过重复、加入空队列、全部已存在、容量超限和不可用；
  中英文与 UIA 状态同步，选择变化或离页会清掉旧消息。批量 UI/VM 与真实会话的 fake
  定向回归和静态 UIA 契约只证明这些逻辑与接线边界，不替代真实 Windows 播放、完整
  Host GUI 或前台验收。
- 同一音频资料栏另提供“下一首播放”。它只在存在当前曲目且当前队列不是随机播放或单曲
  循环时启用；所选音轨按稳定 entry identity 在原顺序队列中移动或插入到当前曲目之后。
  已存在条目保留原 entry ID，仅在队列中移动一次；当前曲或已经位于实际下一位时不改变
  队列修订。操作在当前 session command gate 内原子完成，不打开、替换或重新定位当前
  source，不改变播放/暂停状态和当前位置；队列满且必须新增条目时明确拒绝并保留原队列。
  同一资产若已在队列中出现多次，无法仅凭资产身份确定要移动哪一项；命令返回明确的
  `Ambiguous` 结果且保持原队列、当前曲目和播放状态不变，并提示先移除一个重复项。
  队列修改沿用既有持久化、备份恢复和 512 项容量契约。
- 正式文件库多选栏另提供独立的“将所选音频接着播放”入口；共享页面按钮、双语资源与
  接线由正式库宿主提供，负责端到端调用。音频层公开的稳定接口是
  `AudioPlayerViewModel.PlaceLibrarySelectionAfterCurrentAsync(...)` →
  `AudioPlaybackSession.PlaceBatchAfterCurrentIfAsync(...)`，返回
  `AudioLibraryBatchPlayNextResult`（`Placed`、`AlreadyPlaced`、`QueueFull`、
  `Ambiguous`、`Conflict`、`Unavailable`、`Failed`）；过时的页面/选择、队列修订或
  当前曲目请求返回 `null`，不发布迟到成功。
- 该入口只在至少选中两项、每项都是当前 `Active` 生命周期且明确可用的 Audio、队列
  非空且有有效当前项、非随机播放、非单曲循环、音频命令不忙时提交。共享调用方必须把
  当前查询、选择代次与刷新代次作为 `stillCurrent` 传入；ViewModel 捕获当前加载列表中
  各项的 `AssetId + MetadataVersion`，按 `LibrarySelectionEntry.Ordinal`（列表显示顺序，
  不是点击顺序）排序，不查询未加载行或整张专辑。
- Session 命令串行门在存储加载后、真正修改前重新核对捕获的 `QueueRevision` 与当前
  `EntryId`、调用方 `stillCurrent`、随机/单曲循环状态以及当前资料快照；最后一次回调
  返回后还在状态锁内复核关闭标志与取消令牌，回调中触发取消或启动关闭时不会进入队列写入，
  关闭自身随后按既有路径保存的旧状态与之分列。唯一同资产既有
  条目按原 `EntryId` 整体移动，保留其引用元数据、进度记录和稳定身份；新资产按显示顺序
  只新增一次；未选条目保持相对顺序。选中集合包含当前曲时只跳过当前项，其余选中项仍
  依次排在其后。资产显示名不参与身份匹配，同名但不同 `AssetId` 不会被合并。
- 去重后按净新增数量一次判定 512 项上限：满队列的纯移动允许，满队列夹带任何新增即
  整批拒绝。选中资产对应多个现存条目、候选 `EntryId` 与不同资产占用冲突、重复资产
  选择、随机/单曲循环、空队列/无当前、过时修订/当前曲/选择或取消均不产生部分修改；
  失败不递增队列修订也不保存。已完全就位为 `AlreadyPlaced`，不递增修订/命令修订且
  不调用保存；实际变更只在同一命令门内提交一次队列、递增一次 `QueueRevision` 与命令
  修订，并沿用一次既有自动保存路径。
- 此操作不打开、替换或重新准备播放源，不调用 play/pause/seek/stop，不改音量、播放
  速率、当前位置或已存进度内容；不改变现有存储 schema、恢复、缺失音频重关联、清空
  或关闭保存语义。Application 的 `AudioQueueBatchPlacementTests` 与 Desktop 的
  `AudioPlayerBatchPlayNextViewModelTests` 以纯 fake source/player/store/dispatcher
  验证顺序、身份/进度保持、原子拒绝、修订/保存次数、队列/当前曲失配、取消、活动变化与
  反馈映射；这些定向回归不启动真实 GUI、真实文件/数据库、Windows MediaPlayer 或音频
  输出，不替代真实桌面验收。
- 队列持久格式仍只保存 entry identity 与 asset/version 引用，不保存可变曲名，也不改变
  schema 2。播放器按当前空间的正式库 `AssetId` 投影当前显示名、艺人和专辑；Host 内缓存
  仅服务当前队列展示，最多随现有 512 项上限增长。搜索或筛选替换可见页不会清除其他队列
  条目的名称；重开后即使可见页为空，也会从同一库有界批读恢复。普通播放 tick 不查询；
  显式库刷新及相关元数据、生命周期或 taxonomy 活动才失效并重查。查询失败保留到下一次
  显式失效，不在每次状态刷新中重复访问数据库。该投影不修改队列 revision、播放来源、
  持久快照、D1 备份/迁移或 SMTC 身份。
- 同一有界队列元数据读取还会投影正式库中已有的正 `DurationTicks`。每行按独立
  `EntryId` 显示原媒体时长；同一资产的两个队列条目分别计数，不受当前播放进度、倍速、
  随机播放顺序或正式库当前可见页影响。非正或缺失时长显示 `--:--`，不猜 0；队列总时长
  先对全部已知行做精确 tick 求和，再向下取整到完整整秒，可显示超过 24 小时的值且使用
  宽整数累加避免 32/64 位回绕。逐行时长同样向下取整到完整整秒。
- 部分行未知时显示已知合计并明确另有几首未知；全部未知时明确总时长未知而不显示
  `0:00`；空队列不保留旧摘要。冷启动恢复先显示未知，迟到元数据只在同一 session、
  队列身份和 metadata version 仍匹配时刷新。同版本稀疏响应不能清掉已有时长，跨版本或
  跨空间投影不会借用旧值。请求的完整行缺失时会失效该请求的旧查询缓存；有明确返回行
  时由返回行替换显示名、艺人、专辑和歌曲标题，只有同版本缺失/非正时长可用已知正时长
  补齐。该显示不新增查询次数、文件探测、持久字段或 schema。
- mini-player 提供当前 Host 的应用播放器音量 `0–100` 和独立静音开关，不修改 Windows
  系统或设备音量，也不把音量偏好跨启动保存。数值 `0` 与静音是两个事实；静音期间改变
  数值不会自动解除静音，解除静音会恢复此前保存的数值。音量/静音变化不切歌、不播放、
  不暂停、不 seek，也不改变队列 revision 或持久快照。
- mini-player 另提供当前 Host 会话内的播放速度 `0.75×`、`1×`、`1.25×`、`1.5×`
  和 `2×`，默认 `1×`。倍速只作用于应用自己的当前音频，不修改 Windows/设备的全局速度，
  不跨启动保存，不增加 SMTC、外部协议或持久字段。菜单和按钮只发布 adapter 读回并经
  当前 session 身份复核的实际值；不支持、尚未准备、正在关闭或读回失败时禁用或明确
  失败，不把请求值冒充已应用值。暂停时切速不开始播放；成功倍速在同一 session 的
  Play/Pause、seek、上一首/下一首、手动选曲和自然换曲后继续应用，切页不会重置。
  新建 Host、新 session 或重启恢复默认 `1×`。倍速变化不切歌、不重开 source、不
  seek、不改变音量/静音、队列 revision、当前项、曲目完成状态或持久进度。
- 倍速点击绑定界面同一 session 锁内发布的实际 target ticket（session、空间、
  EntryId、AssetId、metadata version、选择代次和 playback identity）。Desktop
  adapter 在打开新 runtime 后和显式 Play 前按需重应用保留倍速，并在写入后读取
  `MediaPlaybackSession.PlaybackRate`；显式切速读回不符时不发布成功，并尽力恢复此前
  已确认倍速。打开或 Play 前的非关键倍速重试失败会继续按 runtime 实际值播放，不会
  阻断本来可播放的曲目或自然续播。原生 `PlaybackRateChanged` 只发布 rate-only observation：Application 仅更新
  同一 playback identity 的实际倍率或 Unknown，不采用该事件携带的位置/状态，不标记
  进度脏、不排队保存，也不触发 Ended 自动推进；其他普通正式 snapshot 若无法读取
  倍率会清除旧源数字，而不是沿用旧值。Application session 在自身串行命令门内复核 ticket 和 prepared
  Playing/Paused 状态，成功后仅更新 session 的已确认倍速，不增加 transport command
  revision，因此不会抢走已经排队用于 `Ended` 的自动续播。相对 ±10 秒仍按真实媒体
  时间计算，不按倍速换算。
- 进度滑条两侧另提供应用内“后退 10 秒”和“前进 10 秒”。两项只在当前 session
  已准备、当前曲目实际为 Playing/Paused、位置与正时长均为有限实测值且界面发布的
  target ticket 仍有效时启用；未知位置仍记 Unknown，不以 UI 的 `0:00`、保存进度或
  cue 值代替。位置为 0 时禁用后退；位置不足 10 秒时后退目标夹到 0。前进只有剩余
  严格大于 10 秒时启用，使目标严格小于时长；剩余恰好 10 秒或更少时禁用并说明仍可
  使用原进度滑条，避免把精确 EOF 转成换曲或播放失败。普通 tick 会重新计算两个按钮
  的可用态与禁用原因；暂停在 0、播放到 10 秒及跨过 `D-10` 都会及时更新。
- 相对定位按钮点击时使用与当前可视化状态在同一 session 锁内原子发布的 ticket；
  ticket 同时绑定 session、空间、EntryId、AssetId、metadata version、选择代次和
  playback identity。VM 命令门之后，Application session 在自己的串行命令门内先复核
  ticket、Playing/Paused、source/prepared、最新实测位置和边界；只有全部有效才增加
  command revision，并按门内最新位置调用一次 adapter `SeekAsync`。过期、同条目重新
  播放、A→B→A、边界 no-op 或关闭均安静拒绝，不调用 seek/play/pause、不释放当前源，
  也不取消已经排队用于自然结束的自动续播。成功结果仍使用 adapter 的真实 observation
  更新当前进度，并沿用既有自动保存路径；不写新的数据库表，不增加 SMTC 或外部协议命令。
- 用户按下进度滑条时暂时禁用两个相对按钮；按下、释放、PointerCanceled、
  PointerCaptureLost 四个 Pointer 事件通过 `handledEventsToo=true` 跟踪解除抑制；
  `LostFocus` 仍走普通 XAML 事件，控件卸载走 Unloaded 生命周期，也会解除抑制。
  这些新增跟踪只管理相对按钮抑制，原滑条的 PointerReleased 绝对 seek 条件和单次提交
  策略保持不变，不会因跟踪事件另发一次绝对 seek。键盘滑条操作仍走原 KeyUp 路径。
- Desktop adapter 对每个新 runtime 在打开 source 前应用目标音量并读回核对；显式 Play
  前也在同一 runtime 上再次应用、读回，失败或读回不符时不调用 `Play`，由既有 session
  失败/释放路径保留真实错误。静音时先保持静音再写目标数值，解除时先在静音状态写入目标
  数值再解除，避免中间漏音。Pause 不重设音量。滑块使用 `ValueChanged` 单一合并通道，
  不依赖 `KeyUp`/`PointerReleased`；程序回填与用户意图分开，旧命令结果不会覆盖仍在等待
  的新滑块值，失败后控件回到 session 的真实值。
- 有当前曲目时，mini-player 的位置和时长分别读取 session 的当前实测 observation；任一项未知或为负数时只在该项显示 `--:--`，实测 `TimeSpan.Zero` 仍显示 `0:00`，普通时长及小时格式不变。无当前曲目时沿用 `0:00` 显示。恢复队列的 saved progress 不替代未打开 source 的当前位置或时长。
- mini-player 右端时长是当前 VM 生命周期内可键盘操作的显示切换，默认显示当前曲目的总时长；选择剩余模式后显示“剩余 H:MM:SS”或“剩余 M:SS”。偏好在同一 VM 内切歌继续保留，新建 VM/Host 或重启恢复总时长。剩余值只取当前界面已发布 playback ticket 对应的同一 session、`EntryId` 和 `AssetId` 的实测 `Position`/`Duration`，按原始 ticks 相减且不足整秒向上取整；精确结束显示 `0:00`，未知、无效、非正时长、越界位置或旧 playback identity 显示 `--:--`，不借用保存进度、队列时长、滑条显示值或上一首数据。拖动滑条期间仍按 session 的实测位置计算，切换显示只改变文本和 accessible help text，不播放、暂停、seek、切歌、改队列、保存进度或触发 SMTC；帮助信息即使值为 `--:--` 也明确当前模式及可切换方向。
- mini-player 收起状态仍以当前手动队列条目的 `CurrentEntryId` 解析 `AssetId` 和期望 `MetadataVersion`。显示名仍占据主标题，艺人/专辑和状态行保持原合同；只有该当前曲目的可信非空内嵌 Song title 与显示名不同时，才增加一行本地化“歌曲标题”。缺失、来源不可信、加载中或与显示名相同时不占行，也不显示“未知”。该行单行省略并保留完整 accessible name/tooltip；后到的同版补齐或标题变化只在仍为同一当前曲目版本时更新，换曲、空队列、关闭或旧状态不能沿用上一首标题。它不是正式库 `selected`、队列查找结果或 SMTC 标题，不增加查询、播放、seek、队列或进度写入。
- 队列按钮关闭态文本、flyout 标题和无障碍名称使用同一个动态本地化值。位置按 `state.Queue.Entries` 的可见手动顺序和 `CurrentEntryId` 精确匹配；空队列显示 `0` 首，当前行缺失时只显示总数。随机播放的 `PlaybackOrder` 不改变可见列表位置。切换、移动、移除、清空、恢复或新会话改变队列形状时才更新标题；播放位置 tick 只刷新 transport 状态，不重扫或重建队列标题。`MiniPlayerControl` 在加载时监听自身 `Visibility`，变为 `Collapsed` 时只关闭自己的 `QueueFlyout`；卸载时解除回调和残留弹窗。失败保存仍保持控件可见与可继续处理，不因点击清空而提前关闭。
- 队列 flyout 另提供显式的曲名/艺人/内嵌歌名查找。一次显式查找只读当前已解析的完整 `QueueRows` 快照，在内存中生成一次有界匹配集合，不查询正式库可见页、不访问文件系统或标签源，也不按 tick 重复扫描。旧显示名、艺人和专辑匹配与独立的可信 Song title 匹配是并列条件；标题与旧字段不拼接成跨字段命中。首屏按原队列顺序显示前 20 个匹配并给出“已显示/总数”；存在更多匹配时显示“显示更多匹配”，每次从同一快照继续追加最多 20 个，直到末尾，不需要缩小查询或再次扫描。每项保留显示名和艺人/专辑，并在有可信 Song title 时额外显示该标题；没有艺人/专辑时仍可由标题命中。每项显示实际队列位置与完整 queue `EntryId`，因此同名或重复资产条目由稳定 EntryId 区分。选择结果只滚动并聚焦原队列行，不播放、不 seek、不修改队列顺序、revision 或进度；成功/定位中提示包含显示名和可用 Song title，查询编辑、队列成员/元数据代次变化、清空或换 session 会丢弃旧快照与后续页，不会把旧结果聚焦到新队列。当前正在播放行仍使用独立的“定位正在播放曲目”入口。
- 每个查找结果另有独立的键盘可达“切到此曲”按钮，与点击结果正文的“定位原队列行”分离。按钮按当前结果显示的精确结果对象、原 `EntryId`、同队列条目及会话校验；同显示名、同资产重复条目或第二页匹配都不按文本/行号猜目标。当前结果按钮禁用，直接调用也无副作用；VM 命令门内和 session 串行门内均复核当前查询/结果代次、实际行实例、会话、`QueueRevision` 与精确条目。查询变化、重新查找成等值新对象、移除/重排、重建行、关闭或过时排队请求在提交点前拒绝，且不递增命令版本、不启动存储、不释放当前源或保存；前方已完成的 Play/Pause 决定实际切歌后的状态。提交后的切歌沿用原队列行语义：播放/缓冲中播放目标，暂停中选择后仍暂停，队列顺序、音量、静音和倍速保存；已接受后修改查询不会回滚切歌，迟到 UI 回调不能覆盖新请求。
- 冷启恢复的队列可能先显示“未知曲目”，随后才从当前库取得有界元数据。正式库可见页与队列元数据查询使用同一 `MetadataVersion`；可见页只补充自身真实存在的字段，不能以同版本的空字段覆盖已经取得的可信艺人、专辑或 Song title。可见页尚未带标签时仍保留可读显示名，同时把该条目标记为待补全并触发一次有界队列资料查询。查询只接纳当前 asset/version，来自 `Unknown` 来源或不符合 Title 边界的陈旧字符串按缺失处理，不从旧标签复活；SQLite 查询同时排除存储侧 NUL。若新版本清空 Song title，旧标题不能复活。用户在这个窗口显式查找时，界面显示正在载入而不是错误的“没有匹配”；已经能确认的匹配仍可浏览、显示更多并定位。只有同一 session、同一队列身份和同一已提交查询仍有效时，元数据到齐后才自动更新该结果集合。输入变化、换查询、队列变化、关闭或失效 session 会丢弃该待更新请求；元数据最终缺失或读取失败时结束待载入状态，对已知匹配保留并明确标注结果不完整；零个已知匹配时显示“无法可靠确认”，不冒充全队列无匹配。
- “显示更多匹配”只由用户显式点击触发。成功追加后，结果区滚动到本次新增的第一个匹配，使第 21 项及以后的后续页在高度有界的结果列表中立即可见；该滚动不聚焦、不选择或激活匹配，也不滚动原播放队列。用户随后点击具体结果时，才按该结果的稳定 `EntryId` 定位原队列行。远端行尚未被 ListView 实例化时，控件在有限 dispatcher 帧内先请求布局并重试聚焦；每次尝试仍核对 VM、弹窗、两侧集合、查询和结果身份。重试耗尽仍不能聚焦时保留结果并显示明确状态，不静默报告成功。后续点击会作废旧定位请求，关闭、换查询、队列/元数据变化、清空或换 session 均不会把迟到回调应用到新界面。
- 清空沿用 `SetQueueAsync` 的关闭与 per-entry 契约：它会经既有 session 顺序停止/释放当前 source，并只移除已不在队列中的进度和 blocked 条目；repeat、shuffle、音频文件及其他空间队列不变。释放失败时队列保留并显示 `ReleaseUnknown` 权威错误；内存队列已清空但保存为 Failed/Conflict/未确认时，空 mini-player 仍保持可见并明确说明更改未保存，不把内存清空写成持久成功。空队列的保存错误不会由后续普通状态刷新偶然伪装成健康空态。
- 正常清空后保留一次本会话撤销：快照只绑定同一 session 内此次清空产生的空队列修订，恢复使用 `RestoreIfQueueRevisionAsync` 再次核对修订并保持暂停，保留原可见队列、当前项、repeat/shuffle/播放顺序及 `BlockedEntries`，但不恢复旧进度、不打开 source 或开始播放。清空后若队列又被编辑、`QueueRevision` 改变、换 session 或进入关闭，撤销入口失效；恢复完成后该次撤销即消费，再次操作不会重放更早队列。
- 单条移除保留一层本会话撤销。× 按钮只接受当前播放器显示的原行，等待期间封存播放器就停止尚未提交的移除或撤销。
  迟到的旧移除不消耗更新的有效回执。移除和撤销成功时若保存失败或冲突，状态同时提示内存变化与保存问题。
  移除命令在 Application session 的串行
  command gate 内按稳定 `EntryId` 定位，只有当前 `QueueRevision` 仍等于调用方
  观察值时才写入，并返回被移除条目的原始可见位置、是否为移除前当前项、移除后
  队列身份和完成后的 revision。撤销在同一 gate 内再次核对 revision、移除后
  队列身份、当前项以及该 `EntryId` 仍未重新出现，只把该条目插入原可见位置；
  同一 AssetId 的两个不同 EntryId 不会互相替代。有效条目、版本、原位置和
  `BlockedEntries` 随回执保留，旧播放进度不恢复。随机播放下移除一项只从真实
  `PlaybackOrder` 删除该 EntryId，不重新洗牌其余条目；回执记录它在播放序中的
  位置及其直接相邻项，撤销只在仍有效的原顺序中插回。repeat/shuffle 设置变化
  同样改变队列 revision 并使旧回执失效。移除非当前项时若当前 source
  正在播放，撤销保持其 source、位置和播放状态。若移除时当前项被删除但队列仍
  有其他项，撤销只把被删条目插回原位置并保留删除后用户可能已选择、暂停或播放
  的当前项及其 source/位置/状态；只有删除后队列为空时，撤销才把该条目恢复为
  Paused 的合法当前项。撤销不打开 source、不 Prepare、不 Play。回执由 session
  自身唯一挂起对象引用签发并核对，不能由相同 revision/EntryId 字段拼造。后续任意
  队列编辑/选择使 revision 变化、换 session、关闭或清空后，旧撤销失效；新的
  单条移除取代上一张回执，清空撤销与单条移除撤销不会把更早操作重新叠回。
- queue flyout 提供显式的“定位正在播放曲目”：只按当前 `CurrentEntryId` 定位并滚动到可见手动顺序中的对应行，再给该行键盘焦点。它不执行 seek/play/pause、不修改队列或进度；迟到 UI 回调只有在同一控件仍持有该 VM、弹层仍打开、当前集合仍含同一当前行且容器实际取得焦点时才报告成功。当前项、控件或弹层在回调前变化时不会聚焦旧行，也不会误报已定位或自动追随后续播放变化。
- 常驻播放器也保留当前曲目专用“在正式库中显示”：只在显式点击时捕获当前手动队列条目的稳定 `EntryId` 与 `AssetId`，通过正式库既有 exact-asset 导航重新加载无筛选完整列表并选择该资产。它不按标题猜目标、不改队列、不 seek/play/pause，也不写阅读或播放进度；暂停曲目同样可用。请求期间换曲、切空间/关闭、后发 shell 导航或另一请求会取消尚未提交的库选择。只有当前请求、当前条目与当前 shell 代次仍有效时才发布成功或失败文案。
- 当前源码在每个 Host 的精确主窗口 HWND 上创建一个手动 SMTC bridge，使用 `SystemMediaTransportControlsInterop.GetForWindow`；这只是应用负责的这一条 transport，不声称进程内不存在 MediaPlayer preview 自带的其他 transport，也不枚举或控制其它应用。现有播放 adapter 的 `MediaPlayer.CommandManager` 保持禁用，bridge 不创建第二个 MediaPlayer、窗口、Host 或播放列表。
- SMTC 回调在进入 UI dispatcher 前捕获原始 ticket，并且只有当前 ticket 仍精确匹配“最后一次成功发布”的 session/entry/asset/epoch/playbackId 时才 admission；展示更新尚未完成或发布失败时拒绝命令。每个 admission 另带一次可撤销门，seal 只撤销尚未在 Application `_commands` 内提交的请求，已提交的合法命令按正常执行/安全 drain，不用取消冒充身份校验。Desktop 外层 command gate 后，Application session 在真实 `_commands` 门内再次验证，才允许增加 `_commandRevision`，随后才可触发 store、source、queue 或 adapter 操作。过期、无目标或当前能力不允许的请求返回 benign `NoChange`/`StaleTarget`/`Unavailable`，不进入 release/Failed、持久化或自动 Ended 推进。显式 Play 与 Pause 分别映射；Next/Previous 在同一内门重算并保留 repeat/shuffle，端点在 revision 前返回 `NoChange`；Seek 只接受已知正时长内的非负位置。
- restored queue 的 selected-but-unopened 曲目可在 startup Ready 后成为 SMTC 当前目标，但不会打开 source、Prepare 或自动播放；只有显式 Play 才触发 source 打开。系统发布只上报当前已知曲目元数据和实测 state/position/duration；duration 或 position 未知时不构造 seek timeline，并在下一首未知时撤销先前时间轴范围。元数据只使用现有标题/artist/album，不包含文件路径或凭据。
- SMTC 命令使用一个有界的单 worker 队列，状态/位置发布由一个 coalescing pump 消费最新快照；不按 callback 创建无界后台任务，也不加入周期扫描。首次启动若空间尚未完成目录配置，controller 只登记一次待启动请求并保留 presentation 订阅；首次显式播放取得同 Host 合法会话后，VM 恢复 transport readiness，controller 再初始化主窗口 bridge 并发布真实曲目状态。每次启动尝试结束后重读一次当前 readiness，覆盖“唯一 ready 事件落在启动任务清理前”的窗口；未 ready 时不自旋，WinRT 初始化失败后不随普通 tick 重复重试，seal 后不可复活。bridge 初始化或发布不可用时只显示本地化 feature status，应用内播放继续可用。关闭/维护先关闭新 transport 入口并使旧 ticket 失效，再在 UI dispatcher 上解绑、停用、清空并 drain 桥；桥 cleanup 超时保留同一在途任务供重试，随后以独立安全启动的 Hub close task 收尾，最后才 HostStop。迁移 target bridge 在旧 bootstrap Host 退役及 target ownership/observer 确认后才启动；失败清理也先 seal/drain 当次 transport/hub owner，未确认时不销毁其 HWND 或声明替代 Host 完成。桥清理失败仍继续安全 hub drain，但不宣称完整关闭或提前激活替代 Host。
- restored queue 中未映射到当前空间的条目保持 `Blocked`/`RestoreUnmapped`，界面显示明确双语原因并禁用播放 transport；用户仍可从队列移除该条目作为自救，不把它降级成 Unknown 或泛化播放失败。
- adapter 使用单 `MediaPlayer` 和单 `MediaSource`；不启用自动播放或 `CommandManager`。手动 SMTC 只由独立的 Host/window bridge 持有，不复用或替换该自动集成。关闭 prerequisite 顺序为 player、media source、read stream、borrowed lease stream；任一步失败保持可见，重试只继续尚未完成阶段，且 adapter 不关闭 App 持有的 lease stream。
- App shutdown 在 Host 停止前关闭 Audio session；Audio close 失败或超时时 shutdown 不完整，不释放 managed/legacy launch admission。
- Infrastructure 已注册 `IAudioSourceAccessFactory` 单例别名和 `IAudioQueueProgressStoreFactory`；Desktop composition 现注册 singleton `AudioSessionHub` 与 `IAudioLibrarySessionProvider`。provider 串行取得同 binding 的 access/store，并由 Hub 的 `sourceOwnedBySession` 明确 access 归属；未 adopted 的 fresh access 必须释放，释放不确定时保留 exact access 和 gate，下一次 Dispose 重试同一对象，只有确认清理才完成并保持 `ReleaseUnknown` 真相。direct-adapter codec 测试在受控条件下经过 private legacy/SQLite/source factory、只读 lease、dedicated dispatcher 与真实 Windows MediaPlayer；这不证明完整的 App/VM 常驻播放、页面切换或 GUI 重开。
- Desktop 启动只在 `IStartupCoordinator.InitializeAsync` 返回且 `Current.State == Ready` 后调用 singleton `AudioPlayerViewModel.InitializeAsync`。`Initializing`、`SetupRequired` 和 `Failed` 不触 audio provider/source factory，因而 fresh legacy 无目录时不会为音乐恢复制造额外错误或弹窗。初始化是幂等的，与用户播放 command 共用串行 gate；若用户 command 已先取得并操作 session，则启动恢复不覆盖该动作。正常初始化只读取当前 selected host binding 的 queue/progress store 并恢复为 Paused，不执行 `AudioSource.Open`、adapter `Prepare/Play`、catalog 枚举或 managed space 创建；关闭 admission 在 lazy 解析 VM/provider 前同步生效，关闭开始后的迟到 Ready 不再启动 audio。跨 provider await 时，只有关闭事实与关闭形态异常同时成立才抑制竞争：异常须为取消、`ObjectDisposedException` 或 `AudioException(Closed)`，并伴随取消令牌或 closing/closed session；`ReleaseUnknown`、上下文不匹配和持久化等真实失败即使出现在关闭中的 session 仍保持可见。存储加载只在传入 `LoadAsync` 的 token 确实已取消时直接传播且不标记失败；调用方 token 仍有效而存储自身抛出取消或超时时，仍以持久化失败显示。admission 的 cancellation callback 首败会作为 shutdown cleanup failure 交给既有 lifecycle 记录，owned Host/session drain 与最终退出仍继续；已取得 session 后仍由 session 的 closing/lifetime 状态阻止继续恢复，清理失败保持原有 release 真相。纯 fake 启动门控测试覆盖 Ready 门控、幂等、closing 竞争、命令优先和 metadata 恢复模型；不证明真实 Host、数据库、播放器、系统音频、SMTC 或 GUI 重开。
- Application 测试覆盖 ordinary Audio ingest 的 probe/身份失败与恢复；Infrastructure SQLite 测试覆盖 metadata 同事务提交、CAS 和非 Audio 守卫。它们不启动真实 Host、MediaPlayer、GUI 或用户数据；生产 Host 中 selected-space source/store 联动、页面切换和 GUI 仍需单独验证。
- 无窗回归覆盖启动未 ready 后首次真实 VM 播放启动 bridge、单次 ready 事件丢唤醒、ready 启动不重复、WinRT 初始化失败不重试、关闭后迟到事件不复活，以及 pause/play/next 的真实 VM+session 投影；Application transport ticket/admission/endpoint/close 用例另覆盖对应失败分类和所有权。fake adapter/session 测试不启动真实 MediaPlayer、ffprobe、codec、SMTC、音频设备、GUI 或用户数据库；真实 HWND/system panel、键盘按钮、多窗口仲裁、真实所选空间 source access、queue 持久化、音频输出和视觉矩阵仍须独立运行验证。
- `FfmpegAudioProbeIntegrationTests` 覆盖五条 MP3、FLAC、WAV/PCM、M4A/AAC、M4A/ALAC 合成样本经真实 FFmpeg 生成并由真实 ffprobe parser 读取，另有一条 `mp4+m4a` 优先配对的 consumer 用例。样本使用独立 owned temp root、0.25 秒单声道 44.1 kHz 输入、每项 30 秒命令预算、单文件 512 KiB 输出上限和本机预置的 FFmpeg/ffprobe；它不启动 Windows MediaPlayer，也不覆盖 App ingest、SQLite、SMTC、GUI 或网络。

- 队列清空与重选回归覆盖空/活动/暂停队列、停止与 lease dispose 失败、`ReleaseUnknown`、保存 `Failed`/`Conflict`、caller cancel、seal/换 session、健康空态与可见性，也覆盖完成后从头、未完成继续、Prepare 失败后重试和内容变化拒绝。这些回归使用 synthetic source lease、playback adapter、CAS store、内存 progress 与 fake dispatcher，不构造真实 WinUI/Windows MediaPlayer/SMTC；真实音频输出与用户队列重开仍须受控验证。

## 独立文字稿校对与导出工具

- `apps/media-desktop/tools/TraceFold.Media.TranscriptExport` 是独立的离线分段文字稿工具。它读取调用者显式选择的一份 `schemaVersion:1` JSON，可导出 TXT、SRT 或 WebVTT；不开启麦克风、不自动转写、不读取音频、不连接模型，也不进入 I0 持久写域或产品 UI。
- 校对于原稿只读：`TranscriptProofread.mjs` 先以原文件 SHA-256、每段索引、原起止时间和原文建立模板，用户只修改 `correctedText`；应用阶段重新核对这些事实后另存校正 JSON。模板、校正稿和格式导出均使用无覆盖发布，原稿字节不变。
- `apps/media-desktop/tools/TraceFold.Media.TranscriptReview` 是独立的本地审阅页。服务只绑定 `127.0.0.1`，没有目录扫描、远程网络或产品空间访问；用户显式选择合成音频和既有 `schemaVersion:1` 分段 JSON，或 whisper.cpp `v1.9.6` `-oj`/`-ojf` JSON，浏览器原生控件负责播放/暂停，单击片段只 seek 到该段 `startMs`，不自动播放或暂停。只有显式“仅试听本段”会从段首播放并在段末暂停；再次点击可停止，切换段、音频、分段来源、来源稿续校或离页会使旧试听失效，迟到的旧 `play()` Promise 不能停止后来启动的新一段。媒体事件按当前源、`ended`/`paused`/`readyState`、播放头、来源/模板代次和当前卡片复核，旧元素排队事件不能污染新段；音频在段首前或恰在段首结束、在段尾前自然 EOF、或越过段尾后 EOF 分别报告，不把媒体结束冒充字幕段尾暂停。切换到已知不可试听的目标时会先停止本次拥有的旧段，而不留下无人管理播放。浏览器事件调度精度仍是可见误差来源。whisper offsets 已为毫秒，只投影 `offsets.from`、`offsets.to` 与 `text`，不把 `systeminfo`、模型路径或 token 暴露给规范稿/UI；`params.translate=true` 明确拒绝。原始 whisper 字节 SHA 与导入后规范分段字节 SHA 分开记录，后者才绑定校正稿。页面按实际 `audio.currentTime` 标示当前段：空隙明确显示无字幕段，空文本只显示“无可显示文字”，重叠时采用起始较晚的段；更新不抢输入焦点或改写草稿。
- 合并稿的 `import.audio` 提供参考音频字节长度与 SHA-256 绑定。`/api/prepare` 只对合并稿严格投影这两个身份及声明时长/依据，畸形绑定拒绝且不返回 import 私有路径。浏览器按 1 MiB 分片读取用户选择的本地 `File` 并增量计算 SHA-256；长度与摘要均一致后才启用音频控件、片段跳转、试听和当前段定位。同名同长不同字节保持失败；核验中或错误时文字编辑与校正/字幕导出仍可用。文件、来源或页面变化使旧哈希结果失效；同一 `File` 对象复用已完成的本地内容身份。普通分段和单份 whisper 稿不带绑定时保持原操作。
- 审阅页可在重新启动后选择同一原始 schema/whisper 来源及先前下载的 `.corrected.json` 续校。原始来源和续校区域都使用可键盘操作的按钮与隐藏原生 picker；可见状态只以文本区分“当前/候选”和最近一次成功载入的校正文件名，不显示绝对路径，也不与原生“未选择文件”文本并存。取消失败、迟到或脏稿保护不会把未成功选择冒报为已载入；只有来源成功切换后，续校文件名才清除，同一文件可再次选择。恢复前核对来源 SHA、物理段数和逐段时间；只有 `proofreading.correctionsApplied` 与文字变化数一致后才合并校正文字，原来源身份保持不变。已有未导出编辑须经明确确认；等待读取/响应期间发生新编辑、成功续校、成功导出、换源或离页会使迟到恢复或候选失效，不覆盖现稿。
- 每个校对片段可从同一已核验模板的 `expectedText` 只读查看原文，并可在明确确认后仅将当前段恢复到原文；确认后的“撤销恢复”可取回当前段确认前文字。原文保留换行与原始空字符串，空值有可见提示；查看和取消不修改草稿、时间戳或音频位置。恢复会清除旧关键词命中并标记尚未导出，不会 seek/播放、重建卡片、改写其他段或把恢复动作冒充已导出。续校稿仍使用原始来源的 `expectedText`；来源切换后旧卡片和延迟 seek 回调不能修改新来源草稿或定位。
- 原始文字稿候选先按实际字节独立核验；同字节文件不替换当前会话，同名同大小同时间但不同字节仍重新核验。候选开始时绑定当前活动来源、续校/模板代次、草稿修订和源对象，跨异步读取或服务响应后重新核对。取消、失败、过时、同字节复用和文件对话框取消保留当前来源、草稿、续校文件名和导出绑定；只有有效候选且用户明确确认后才成功提交一次，随后从新来源建立会话。
- 审阅页与命令行共用同一校对和时间/序列校验、TXT/SRT/WebVTT 格式化路径。浏览器下载的新校正稿或字幕不写成原目录旁车文件，也不把下载行为描述为产品持久化。真实听感、文件选择器和最终视觉仍由用户在前台确认。
- `AudioTrackPrepare.mjs` 是同一独立工具目录中的离线音轨准备入口。它用固定本机
  FFmpeg/FFprobe 列出并显式选择普通本地文件中的音频流，将选轨导出为 16 kHz 单声道
  PCM16 零起点 WAV，再按实际样本帧切成 WAV 分片并生成现有合并器可读取的
  `merge-input.json`。FFprobe 和 FFmpeg 输入都限定为 `file` 协议，不使用网络协议。
  FFmpeg 的 WAV 通过 stdout pipe 写入由工具 `wx+` 排他创建并持有的文件，关闭后
  再回填实际 RIFF/data 长度，避免把同名外来 WAV 错当本次输出。多音轨/视频/非零
  音频起点时，审阅零点是所选轨参考 WAV 的首
  样本，不保留容器或视频 PTS。分片清单起点向下取整到毫秒、时长向上取整且至少
  1 ms，因此最后一个单样本片仍可进入现有合并合同。普通失败或取消后的清理只点删
  本工具登记的具名文件，只删除已知空目录；额外内容或占用会保留并报告部分清理。
  可选 `--skip-digital-silence` 默认关闭；开启后仅跳过整片 PCM16 样本全部精确为
  零片的 whisper 任务，并在同一次分片读取中完成判定。全零 WAV 仍按既有排他创建
  和 SHA 规则落盘；`PREPARED.json` 分别记录源 PCM 帧范围、可重建 WAV 摘要和真实
  落盘 chunk，并保留跳过原因。`merge-input.json` 只列非零片；全零时返回
  `no-transcribable-audio`，保留实际 WAV 但不生成合并清单或空 whisper 目录。
  该功能不推断语音、音乐或环境声。
  当前只支持 RIFF WAV，RF64 明确拒绝；工具不运行 whisper/模型，也不证明片间
  声学同源。实际命令和边界见
  `tools/TraceFold.Media.TranscriptReview/README.md`。

## 真实 MediaPlayer 验证

`WindowsMediaPlaybackIntegrationTests` 的 3 秒 WAV Fact 仅在 `TRACEFOLD_WINDOWS_MEDIA_PLAYER_PROBE=1` 且提供 `TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT` 时运行。创建新一轮目录前，测试以 Win32 canonical identity 验证已有父目录位于当前工作区的 `.cache/tmp` 或 `artifacts/evidence` 物理边界内，并保持父目录 guard，随后创建、复核并保留新的 GUID 子叶；lexical path 或单个 reparse alias 不能证明 owned scope。

该 Fact 生成 3 秒单声道 PCM WAV（不调用 FFmpeg），使用当前 SID、真实 Win32 root identity、私有 legacy admission、owned SQLite/library、production source/store factories、dedicated WinUI `DispatcherQueue` 与 production `WindowsMediaPlaybackAdapter`。它覆盖 Prepare 保持 Paused 且在显式 Play 前不推进、App-owned queue 的 Play→measured position、Pause、Seek、Ended，以及 Stop→lease→adapter→access→factory→parent admission 的确认顺序；no-autoplay 断言要求前后位置均为 known、差值为有界非负值。Unknown 不视为通过。operation 首败与清理首败按 primary-first Aggregate 保留，不以后续 dispose 覆盖原错误；Stop/Close 或任一 prerequisite 未确认即停止同一 close/后续 Dispose、Hub drain、factory/dispatcher/parent cleanup，剩余对象进入 test-process-static retained 集合并列出 stage/type。该覆盖不外推到全部音乐、多 codec、audible listening 或 ReleaseUnknown 故障恢复；系统音量、SMTC、GUI 与 Open/lease ReleaseUnknown 故障注入仍须单独验证。

`WindowsMediaPlaybackCodecIntegrationTests` 是独立 opt-in 的 direct-adapter codec 运行，要求 `TRACEFOLD_WINDOWS_MEDIA_PLAYER_CODEC_PROBE=1` 和 `TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT`；fixture 根同样须位于工作区 `.cache/tmp` 或 `artifacts/evidence` 下，每次创建新的 GUID 子目录。测试读取本机预置的 FFmpeg/FFprobe；例如维护者环境可使用 `C:\Program Files\ffmpeg\bin`，但该路径不随 clone 提供，也不是公共前提。运行前后应按测试中的固定长度和 SHA-256 常量核对，或按实际本机安装位置准备匹配工具；缺少工具属于运行前提未满足，不是产品功能故障。

codec 定义用真实 process 生成 2 秒、44.1 kHz、单声道样本，覆盖 MP3/libmp3lame、FLAC、WAV/PCM s16、M4A/AAC 和 M4A/ALAC；随后经 production ffprobe parser、private legacy/SQLite/source factory、只读 lease、dedicated WinUI dispatcher 和 production `WindowsMediaPlaybackAdapter` 执行 Prepare、Play、实测位置增长、Pause、75% duration Seek 和 Ended。每行 operation 预算 35 秒、状态预算 10 秒；调用方可另设外层观察预算，超时只记 Unknown 并保留原 handle 与现场。

已知限制：FLAC raw observation 在 Seek 返回 1.5 秒后曾记录 Playing/Paused/Ended 的 Position 为 `71.2290689` 秒，而 NaturalDuration 始终为 2 秒。当前测试等待 Ended 并检查 journal，不检查 Ended/后段 Position 上界，因此测试通过也不能宣称 FLAC 定位、后段位置或完整音乐链正常，根因保持 Unknown。短 FLAC 的 probe/MediaPlayer 时长一致性也是独立限制。该验证为 direct-adapter 范围，不构造 `AudioPlaybackSession` 或 `AudioPlayerViewModel`，不能证明异常位置会进入 App 进度、UI 或持久化，也不覆盖真实 GUI、SMTC、系统音量或听音质量。

## 真实 FLAC 扫描、入库与 Library 读取

`AudioIngestProductionFlowTests` 的 `Ordinary_audio_scan_real_probe_ingest_and_library_detail` 是独立 opt-in 的真实组件流，要求 `TRACEFOLD_AUDIO_INGEST_PROBE=1` 和 `TRACEFOLD_AUDIO_INGEST_FIXTURE_ROOT`。fixture 父目录必须已存在且位于工作区 `.cache/tmp` 或 `artifacts/evidence` 下；测试创建新的 `audio-ingest-{GUID}` 叶，以 `CreateNew` 建立空 SQLite 数据库并执行迁移。该 Fact 使用本机预置的真实 FFmpeg 生成不超过 2 MiB 的 0.25 秒 FLAC，执行两次 Inbox scan，形成 Ready Audio 项，再经 production ingest probe/metadata/store 和 Library detail 读取；验证源文件移动到 Library 后内容哈希不变，并在结束时以独占方式重读数据库。FFmpeg/ffprobe 的文件大小和 SHA-256 在前后复核，operation 预算 35 秒，fixture 保留。该覆盖不包括 production Host、私有 namespace admission、真实用户 SID/session、播放器、解码或 GUI。

## 运行前提与定向入口

真实进程测试应从仓库的 `apps/media-desktop` 目录执行。项目目标框架、restore、隔离 TEMP/TMP 和 TRX 约定见[开发入门](getting-started.md)、[环境约定](../ENV_CONVENTIONS.md)与[测试说明](testing.md)；首次使用或依赖变化时先完成 restore；只有已 restore 才可直接使用 `--no-restore`。单项入口使用 `dotnet test <project> --no-restore --filter "FullyQualifiedName=<FQN>"`；FFmpeg/probe 类使用 `FullyQualifiedName~`。WAV 与 codec 使用 `tests/TraceFold.Media.Desktop.Tests/TraceFold.Media.Desktop.Tests.csproj`，FFmpeg/probe 与真实 ingest 使用 `tests/TraceFold.Media.Infrastructure.Tests/TraceFold.Media.Infrastructure.Tests.csproj`。

- WAV：设置 `TRACEFOLD_WINDOWS_MEDIA_PLAYER_PROBE=1`、`TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT`，定向到 `TraceFold.Media.Desktop.Tests.Audio.WindowsMediaPlaybackIntegrationTests.Real_wav_prepare_transport_end_and_cleanup_follow_app_ownership`。
- Codec：设置 `TRACEFOLD_WINDOWS_MEDIA_PLAYER_CODEC_PROBE=1`、`TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT`，定向到 `TraceFold.Media.Desktop.Tests.Audio.WindowsMediaPlaybackCodecIntegrationTests.Real_ffmpeg_codec_sample_prepares_plays_seeks_and_ends`。
- FLAC 扫描到 Library：设置 `TRACEFOLD_AUDIO_INGEST_PROBE=1`、`TRACEFOLD_AUDIO_INGEST_FIXTURE_ROOT`，定向到 `TraceFold.Media.Infrastructure.Tests.Integration.AudioIngestProductionFlowTests.Ordinary_audio_scan_real_probe_ingest_and_library_detail`。
- FFmpeg/probe：显式定向 `TraceFold.Media.Infrastructure.Tests.MediaTools.FfmpegAudioProbeIntegrationTests`；该类没有启用变量，但会启动本机预置的真实 FFmpeg/ffprobe。

上述 fixture 环境变量只接受已存在且位于工作区 `.cache/tmp` 或 `artifacts/evidence` 下的 owned 父目录。FFmpeg/ffprobe 是本机测试输入，不随 clone 提供，也不由普通 `TraceFoldFfmpegSourceRoot` 发布属性自动改向；维护者环境可使用例如 `C:\Program Files\ffmpeg\bin`，但应按实际安装位置准备并在运行前核对测试要求的身份常量。未设置相应启用变量时，WAV、codec 和 ingest Fact 会跳过；跳过的结果不能记为通过。
