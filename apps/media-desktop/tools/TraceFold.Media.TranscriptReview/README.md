# TraceFold Transcript Review

独立本地文字稿审阅入口。它服务 `127.0.0.1` 上的静态页面，由用户显式选择一份本地
音频和一份 `schemaVersion:1` 分段 JSON，或一份 whisper.cpp `-oj`/`-ojf` JSON；
不扫描目录、不读取麦克风、不联网、不启动模型、不自动转写、不启动 TraceFold 产品，
也不接触业务数据库或用户空间。

## 正常入口

在仓库根执行：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptReview/TranscriptReviewServer.mjs --open
```

服务仅绑定 `127.0.0.1`，端口默认由系统分配。也可以先运行不带 `--open` 的命令，再用
打印出的 URL 打开浏览器。页面需要保持此本地服务运行；完成校对后关闭控制台窗口。

## 使用流程

1. 选择合成音频，以及已有分段 JSON 或 whisper.cpp `-oj`/`-ojf` JSON。
2. 使用浏览器原生音频控件播放或暂停；页面根据实际 `audio.currentTime` 显示当前
   字幕段。单击任一片段只 seek 到其 `startMs`，不自动播放或暂停。需要试听时，
   显式点击该段的“仅试听本段”：从段首开始播放，到段末自动暂停；再次点击可停止，
   点击另一段会切换到那一段。浏览器媒体事件有调度粒度，不能在任意毫秒精确停下；
   页面按实际观测到的播放头报告结果。
   播放或拖动到目标位置后，可显式点击“定位当前播放段”。页面在点击时重新读取
   `audio.currentTime`，按既有 `[startMs,endMs)` 索引定位到当前校对段并聚焦其
   可编辑文本框；该动作不 seek、不播放/暂停、不修改文字或下载状态，也不自动追随
   后续播放。空隙、无音频或音频元数据尚不可用时会说明原因，不选择相邻段，
   也不滚动或主动聚焦任何段文本框。
3. 在“校对文本关键词”中输入文字，使用“上一匹配/下一匹配”定位到校对稿中
   匹配的片段；定位只 seek，不自动播放。
4. 修改一个或多个片段的校对文本。
5. 下载校正 JSON，或选择 TXT/SRT/WebVTT 后下载格式化字幕。

## 查看与恢复原文

每个片段提供可键盘操作的“查看原文”和“恢复到原文”按钮。原文来自本次成功核验的
模板 `expectedText`，保留中文、换行和原始空字符串；原文为空时显示明确提示。

- “查看原文/隐藏原文”只切换只读面板，不修改草稿、不改变导出身份、不 seek，也不
  重建片段卡片。
- “恢复到原文”只在当前文本与原文确实不同时可用，并先要求确认。取消不会修改
  当前段或其他段。
- 确认后只替换当前段的校对文本，自动清除旧关键词命中并标记尚未导出；这不等同于
  已导出校正稿。此时可点击“撤销恢复”取回确认前的当前段文字。其他段、时间戳、
  音频位置和搜索语义保持不变。
- 加载续校稿后，原文仍取自同一已核验原始来源。切换来源后，旧卡片按钮和迟到回调
  不能修改新来源草稿。

## 续校已下载的校正稿

页面第二项是“原始分段 JSON 或 whisper.cpp JSON”。原始来源成功载入后，
“已下载校正 JSON（续校）”区域会启用可键盘操作的“选择校正 JSON”按钮；
隐藏的原生文件选择器不会显示矛盾的“未选择文件”文本，按钮旁只显示最近一次
成功载入的文件名。选择器取消、读取失败、错源或迟到结果不会替换该文件名；
重新选择或清空原始文字稿会清除续校稿状态。再次选择同一文件仍会重新执行核对。
服务端会重新核对：

- 原始文件/whisper 规范化来源绑定；
- 物理段数与逐段起止时间；
- `proofreading.correctionsApplied` 与实际文字变化数。

全部通过后才合并校正文字；原始来源 SHA、段顺序和时间保持原身份。错误、错源、
段数/时间变化或虚报修订都会拒绝，且不修改当前草稿。

若当前草稿有尚未导出的编辑，浏览器会先要求明确确认。等待文件读取或服务响应期间
若又发生编辑、换源或离页，旧结果不会覆盖新内容，需要重新选择校正稿。

短场景：

1. 选原始 JSON 和合成音频，改第 1 段，下载校正 JSON。
2. 关闭页面和本地服务，再重新启动审阅页。
3. 重新选择合成音频，再选择同一原始 JSON。
4. 用“选择校正 JSON”按钮选择刚下载的校正 JSON；按钮旁应显示该文件名。
5. 确认第 1 段修改已恢复，继续修改第 2 段并再次下载。
6. 新校正稿应同时保留第 1、2 段文字和全部原始时间。

服务端复用 `TranscriptExport.mjs` 的校验和格式化器，以及
`TranscriptProofread.mjs` 的来源 SHA、时间、原文和重复索引保护。原分段文件只读；
校正 JSON 和字幕都由浏览器保存为新下载文件。

## 离页与刷新保护

页面只在整份当前校对稿既不等于原始 `expectedText` 集合、也不等于最近一次可续校
快照集合时注册标准浏览器 `beforeunload` 提示，并明确说明浏览器可能不显示该提示。
没有风险时不保留该监听，避免影响正常页面生命周期。

- 已发起下载的校正 JSON 只有在返回时仍对应当前完整草稿，才成为下一次续校的
  可恢复基线；磁盘实际落盘未经页面核验。TXT/SRT/WebVTT 只是格式化提交，
  不形成可续校快照，因此不会解除保护。
- 导出等待期间继续编辑时，旧快照仍可下载，但保护保持。全部片段都改回原始
  `expectedText` 时不需要额外下载；只把部分段恢复原文、另一些段仍沿用下载稿，
  会形成混合状态，不会被视为某一份完整快照。
- 浏览器取消刷新/关闭后，当前来源、续校文件身份、草稿、关键词操作、音频试听和
  显式导出仍继续可用。真正离开且不是 bfcache 保留时才停止本页试听、撤销来源/
  音频代次并释放对象 URL；`pagehide.persisted === true` 不做这些失效处理。

## whisper.cpp JSON 导入

页面会识别 `transcription[]` 形状。固定候选契约来自 whisper.cpp `v1.9.6`：

- 只投影 `transcription[].offsets.from`、`transcription[].offsets.to` 和
  `transcription[].text`。
- 上游 offsets 已是毫秒，导入时不再乘 10。
- `systeminfo`、`params.model`、`tokens`、`timestamps` 等字段不会进入规范化结果、
  校对模板或 UI。
- `params.translate === false` 可作为原文语言导入；`true` 明确拒绝，因为当前
  `schemaVersion:1` 没有译文 provenance，不能把英文译文冒充原文。
- 零段 `transcription: []` 是合法空文字稿；空文本段保留为空段，损坏 JSON、
  非法范围或乱序仍然失败。

导入生成现有 `schemaVersion:1 / segments[]` 文档，并在 `import` 元数据中保存
whisper 原始 JSON 字节的 SHA-256。校正文件继续由规范分段 JSON 字节的 SHA-256
绑定；这两个身份分开显示、分开验证，不能互相替代。

候选选择使用独立代次；只有新来源完整校验并成功提交时才推进活动来源代次。旧的
校验失败或迟到结果不能覆盖当前选择。导出在点击时固定该次来源内容、显示名称和
格式，等待返回后若来源已经更换则丢弃旧结果。音频选择也有独立代次：切换音频后，
旧音频迟到的元数据回调不能对新音频执行片段定位。同一音频尚未完成元数据读取时
连续选择多个片段，只保留最后一次点击；新的音频选择或清空会撤销此前未执行的 seek，
并停止当前显式试听。

## 合并稿参考音频身份

由长音频多段 whisper 结果合并出的标准稿声明了原参考音频的
`import.audio.lengthBytes` 与 `import.audio.sha256`。`/api/prepare` 只对
`import.kind=whisper.cpp-segment-timeline/v1` 的合并稿核验并返回这四个稳定字段：

- `lengthBytes`
- `sha256`
- `durationMs`
- `durationEvidence`

畸形合并音频声明以 `merged_audio_binding_invalid` 拒绝。服务端不返回 import 中的
本机路径；普通 `schemaVersion:1` 分段稿和单份 whisper `-oj`/`-ojf` 的
`audioBinding` 为 `null`，继续按原流程使用。

浏览器选择本地音频后，不使用名称或媒体时长替代内容身份：

- 按 1 MiB 分片读取实际 `File` 字节并增量计算 SHA-256；不整文件读入内存，不上传音频。
- 实际字节长度与 SHA-256 都匹配时才显示“音频已与合并稿绑定一致”。
- 同名、同长但不同字节明确显示期望/实际摘要并保持未通过。
- 同一 `File` 对象完成核验后再次选择会复用它已完成的内容身份，不重复读取。
- 文件切换、文字稿来源切换或离页会推进代次；旧分片读取的迟到结果不能发布到新会话。

绑定等待、核验中、失败或不可读时，原生音频控件、普通片段跳转、“仅试听本段”、
“定位当前播放段”和关键词音频 seek 均停用。校对文本、当前草稿、恢复保护以及校正
JSON/TXT/SRT/WebVTT 导出不受影响，用户可继续保存文字工作并改选正确音频。

## 准备原音轨与 WAV 分片

同一音频需要交给 whisper.cpp 分段处理时，可先使用独立音轨准备入口。它使用固定的
本机 FFmpeg/FFprobe 路径，并在运行前后核对文件长度与 SHA-256；不接受 URL 或 UNC
输入。FFprobe 探测和 FFmpeg 选轨提取的实际输入选项都在输入文件前明确使用
`-protocol_whitelist file`，不是只依赖最外层路径检查。FFmpeg 不直接打开规范化输出
路径：工具先用 `wx+` 排他创建并登记 owned 文件，再把该句柄作为 FFmpeg 的 stdout
pipe 接收 WAV，关闭后在同一句柄内回填实际 `RIFF`/`data` 长度。源文件、目标目录和
工具均只由调用者显式给出。

列出源文件中实际存在的音频流：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptReview/AudioTrackPrepare.mjs --list-tracks C:\samples\meeting.mp4
```

`streamIndex` 是 FFprobe 的全局流索引，从 0 开始；选择时只接受实际
`codec_type=audio` 的索引。下列 PowerShell 命令将用户确认的音频流导出为
16 kHz、单声道、signed 16-bit PCM WAV，并按整秒长度切片：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptReview/AudioTrackPrepare.mjs --source C:\samples\meeting.mp4 --stream-index 1 --output-dir C:\samples\meeting-prepared --chunk-seconds 30
```

可选追加 `--skip-digital-silence`。该开关默认关闭，默认调用仍输出全部分片和包含
全部分片的 `merge-input.json`。开启后，工具在同一次 PCM 分片读取中检查每个
16-bit 样本；只有整片所有样本都精确为 0 时才跳过该片的 whisper 任务，WAV 仍按
既有排他创建与 SHA 规则实际保留。
单个 +1、-1 或其他非零音调都不会被跳过。`PREPARED.json` 仍按原帧序列出全部片的
源 PCM 帧范围、按同一 WAV 头与采样可重建的摘要，以及真实落盘状态；跳过片的
`diskChunk` 指向真实 WAV 及其长度/SHA，并记录
`digital-silence-all-pcm16-samples-zero`；`merge-input.json` 只列非零片，原轨总时长
和前/中/尾时间空隙不变。全零时命令成功返回
`status: no-transcribable-audio`，保留所有全零 WAV，但不生成
`merge-input.json` 或空 `whisper/` 伪工作项。该判据不识别语音、音乐或环境声，
只认精确数字零。

`--chunk-seconds` 取 1 到 3600 的整数，默认 30。目标目录必须是尚不存在的绝对
路径。输出包含：

- `selected-track.wav`：所选轨的零起点审阅参考音频。
- `chunks/chunk-00000.wav` 等：按实际 PCM 样本帧切出的 WAV。
- `whisper/`：`merge-input.json` 预期的 whisper.cpp `-oj`/`-ojf` 输出位置。
- `merge-input.json`：现有多段合并器可直接读取的简式清单。
- `PREPARED.json`：源、选轨、工具、WAV 和每个分片的实际长度/SHA、帧数及时间映射。

时间线约定：

- 审阅时间为所选轨解码后的零起点时间。容器/video PTS 不保留，所选音频首个样本
  之前的容器前导空隙也不保留。存在视频、多音轨或非零音频起点时，这表示审阅零点
  是 `selected-track.wav` 的首个样本，而不是原容器时间轴零点。
- 分片边界首先由 16 kHz PCM 样本帧确定；各片首尾相接、无重叠。清单起点按
  `floor(frame * 1000 / 16000)` 毫秒记录，时长按
  `max(1, ceil(frameCount * 1000 / 16000))` 毫秒记录。
- 一个 16 kHz 样本为 0.0625 ms；最后不足整毫秒的尾片仍保留在独立 WAV 中，清单
  记录为至少 1 ms，不会被四舍五入丢弃，也不产生 `durationMs=0`。
- 当前规范化器要求 RIFF/WAVE。若 FFmpeg 因超大数据产生 RF64，工具明确报
  `audio_wav_rf64_unsupported`，本切片不宣称任意文件大小可用。

准备目录先写入同父目录的随机暂存叶，全部成功后才作为新目录发布，清单中记录的是
发布后路径而不是暂存路径。取消、FFprobe/FFmpeg 失败、源或固定工具身份变化、分片
数量超限或目标已存在时不覆盖已有目录，并在本轮子进程实际结束后清理。清理只点删
本工具登记的具名文件，再按空目录删除已知目录；出现额外文件、外来内容或占用时保留
现场，并把 `complete=false`、保留路径和稳定错误码附在原失败信息上，不递归删除或
吞掉首因。JSON、分片和 normalized WAV 都只有在排他创建取得句柄后才进入 owned
集合；同名外来标记即使 FFmpeg 返回退出码 0 或碰巧是有效 WAV，也不会被登记、改写
或并入成功清单。源文件只读，哈希和切片复制均使用有界缓冲区。

将每片交由现有本地 whisper.cpp 处理时，WAV 输入为
`chunks/chunk-00000.wav` 等，对应 JSON 写到清单列出的 `whisper/chunk-00000.json`
路径。工具不需要调用者手算哈希或毫秒偏移。随后从任意工作目录直接运行：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptReview/WhisperSegmentTimelineMerge.mjs --simple-manifest C:\samples\meeting-prepared\merge-input.json --output C:\samples\meeting-merged.json
```

合并稿可和 `selected-track.wav` 一起交给本审阅页。工具不运行 whisper、模型或自动
转写，也不能证明操作者的音轨选择与外部处理结果在声学上同源。

## 长音频多段结果合并

当同一长音频由调用者分成多个区间分别运行 whisper.cpp `-oj`/`-ojf` 时，使用简式
输入生成一份现有审阅器可直接载入的 `schemaVersion:1` 标准稿：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptReview/WhisperSegmentTimelineMerge.mjs --simple-manifest <absolute-simple.json> --output <absolute-new-segments.json>
```

简式输入只需要音频路径、操作者声明的音频总时长，以及每片路径/起点/时长：

```json
{
  "schemaVersion": 1,
  "kind": "tracefold.whisper-segment-merge-simple/v1",
  "audioPath": "C:\\samples\\long-audio.wav",
  "audioDurationMs": 30000,
  "chunks": [
    {
      "path": "C:\\samples\\part-000.json",
      "offsetMs": 20000,
      "lengthMs": 10000
    }
  ]
}
```

工具从本次实际读取自动填入音频与各片的字节长度、SHA-256，以及固定策略；操作者
无需手算哈希。每个路径仍必须显式给出，不按文件名、时间或目录自动发现。片内
`offsets.from/to` 已经是相对该片开头的毫秒；合并只加一次 `offsetMs`，不会再乘
10。片内范围必须落在 `0 <= from < to <= lengthMs`。

需要预先固定全部输入的自动化流程仍可使用严格 manifest：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptReview/WhisperSegmentTimelineMerge.mjs --manifest <absolute-strict-manifest.json> --output <absolute-new-segments.json>
```

严格模式使用 `kind: tracefold.whisper-segment-merge-manifest/v1`，必须显式提供
原始音频 `lengthBytes`/`sha256`，以及每片的 `inputBytes`/`inputSha256` 和重复的
`sourceAudioLengthBytes`/`sourceAudioSha256`。工具逐项与实际字节核验；任一 pin
不符即失败。输出中的 `import.mergeInput.kind` 会区分 `simple-manifest` 与
`strict-manifest`，并保存本次输入 JSON 的 SHA-256。

- 两种模式都固定记录 `mappingSource: operator-declared`。本工具核验文件字节、
  摘要和声明的
  时间区间，不能证明操作者给出的切分边界在声学上确实连续或同源。
- 音频总时长和 `durationEvidence: operator-declared` 是显式时间线边界；
  本工具不调用 FFmpeg/FFprobe、不播放音频，也不从文件字节猜音频时长。
- 简式模式把所有片自动绑定到同一次音频读取身份；严格模式要求每片重复声明该
  长度与 SHA-256，任一不同来源直接拒绝。
- manifest 中的片可乱序，输出按 `offsetMs` 稳定排序；相邻片和空隙允许，重叠片
  拒绝；同一 whisper 片内已经合法的段重叠仍按现有 `schemaVersion:1` 语义保留。
  零段结果和空文本段均保留其真实段数，不伪造文字。
- 每片 whisper JSON 必须显式 `params.translate: false`；翻译模式仍拒绝。
- 输出只保留原音频长度/SHA/声明时长、manifest SHA、片偏移/长度/输入 SHA/段数和
  策略，不写本机路径、`systeminfo`、`params.model` 或 token 内容。
- 目标文件必须尚不存在；失败不创建输出，原音频、manifest 和每个 whisper JSON
  均只读。
- 合并结果最多 100,000 段，最终标准 JSON 最多 16 MiB；单片仍沿用正式审阅输入的
  16 MiB 上限。逐段累积时按该段在最终数组中的实际序列化字节作确定下界，超过上限
  即提前拒绝；全部完成后再按最终 UTF-8 字节做一次精确上限检查。不使用固定留白
  或近似加值，因此实际低于上限的稿件不会被预检误拒。

合并后，正常审阅页面直接选择该标准稿和原音频；校对、试听、续校、TXT/SRT/WebVTT
均走原有消费者。合并稿的 `sourceSha256` 是最终标准稿 JSON 字节摘要；输入 JSON
摘要记在 `import.mergeInput.sha256`，每片 whisper 原始摘要另记在
`import.chunks[].inputSha256`，这些身份不混用。

## 切换原始文字稿来源

文件选择区用可键盘操作的“选择原始文字稿”按钮打开隐藏的原生选择器，并分别显示
“当前”来源和“候选”来源；不再显示原生“未选择文件”与当前来源并存。重新选择
分段 JSON 或 whisper.cpp JSON 时，候选先在独立代次中读取、校验；当前会话在校验
成功前继续可编辑、复制、导出和定位。

- 候选与当前来源的实际字节相同，直接保留当前草稿、续校文件名和导出身份，不以
  文件名、大小或修改时间代替内容比较。
- 不同来源只在完整校验成功后处理。当前会话有校对内容时，浏览器要求明确确认；
  取消后当前会话不变。
- 候选错误、文件对话框取消、等待期间发生新编辑或又选择其他候选时，旧候选不能
  替换当前来源或清除草稿。
- 候选开始时会绑定当前活动来源、续校/模板代次、草稿修订和文件对象；核验期间若
  编辑、成功续校、成功导出清脏或活动来源变化，候选过时并提示重新选择，不再弹出
  迟到的替换确认。
- 成功切换只提交一次：此时才推进活动来源代次、关闭旧会话、清除旧续校稿显示并
  从新来源建立校对模板。迟到候选不会覆盖后来的来源。
- 选择成功后原生文件输入会被清空，便于再次选择同一文件；不向该输入写入绝对
  路径。新来源首次自动载入仍保持原流程。

“定位当前播放段”与片段点击和试听是三个独立入口。它只读取显式点击时实际可用的
播放头；位于字幕空隙时不选择相邻段，也不滚动或主动聚焦任何段文本框。定位到有效段后直接滚动到该段
文本框中段，再以 `preventScroll` 聚焦，避免长原文卡片或浏览器默认聚焦滚动把编辑框
带离视口；不改变
当前草稿、关键词命中、试听归属、导出快照或播放控制。换源、清空来源或页面离开后，
旧卡片不能被新定位入口复用。

播放期间使用加载时建立的一次性时间索引：先二分到不晚于当前时间的起点窗口。若最近
片段本身仍覆盖播放头，或在最近片段结束后的空隙中，直接返回结果；只有较晚片段均已
结束、但更早片段仍可能覆盖播放头时才查询区间最大结束时间树。不会在每个
`timeupdate` 重建索引，也不扫描全部已结束片段。`[startMs, endMs)` 半开边界、无片段
空隙、起始时间较晚优先，以及同起点时与原扫描一致的结束时间/段序决胜规则保持不变。
普通时间指示更新不调用 `focus()`、不修改校对草稿，也不调用 `play()` 或 `pause()`。
显式“仅试听本段”使用独立播放入口：到达 `[startMs,endMs)` 的段尾后暂停；手动
跳转、切换音频或分段来源、来源稿续校、离页会撤销旧试听 token，旧 `play()` Promise
的迟到成功或失败不能停止之后启动的新一段。试听不写稿，不改变导出或关键词状态。
媒体自然 EOF 不冒充“在字幕段尾暂停”：音频在段首前或恰在段首结束时明确不可从
段首试听；音频在段尾前自然结束、或到 EOF 时已越过段尾，分别报告实际状态。排队的旧 `ended` /
`emptied` / `pause` / `timeupdate` 必须同时通过当前音频源、`ended`/`paused`/
`readyState`、播放头、来源/模板代次和当前卡片核对后才能影响新试听。

关键词只匹配当前校对文本，按片段列表顺序建立命中；“下一/上一”不自动播放。
关键词、音频、分段来源或任意校对文本变化都会清除旧命中，必须重新查找。搜索命中
只定位到片段起点，不做全文高亮或精确词内偏移承诺。

## 验证

```text
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/transcript-review.test.mjs \
  <absolute-new-fixture-directory>
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/transcript-review-dom.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/transcript-source-switch-dom.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/transcript-original-restore-dom.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/transcript-segment-preview-dom.test.mjs
node --test apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/audio-track-prepare.test.mjs
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptReview/tests/transcript-merge-timeline.test.mjs <absolute-new-fixture-directory>
```

验证覆盖本地静态入口、显式文件选择、非首段 seek 3.000 秒且无 play/pause 调用、
显式“定位当前播放段”按实际播放头聚焦可编辑段、空隙不移动焦点且不 seek/播放、
换源后旧 DOM 不被新定位复用、同一校对/格式化路径、A→B 迟到/失败选择隔离、
点击时导出身份、旧音频延迟 seek
失效、同音频连续点击只执行最后一次、来源和时间保护、当前段空隙/空文本/重叠边界、
切音频与切分段清旧状态、关键词下一/上一、改稿清除旧命中、无自动播放、播放期间
不重建卡片、路径穿越拒绝与导出后原文件不变。换源专项还覆盖确认取消/失败后保留
当前来源、草稿、续校文件名与导出绑定，同字节复用，同名同大小同时间但不同字节，
等待期间新编辑，以及 A→B 迟到候选不能覆盖 B。原文专项覆盖只读查看不写稿、取消
恢复、确认恢复到多行原文、撤销恢复、空原文、其他段保持、导出使用恢复后的当前
文本、续校后原文来源、切源后旧卡片和延迟 seek 失效，以及不播放、不重建卡片。
试听专项覆盖显式点击才播放、段尾暂停、再次点击停止、A→B 切换、旧 Promise 迟到、
手动 seek、切音频、切来源和离页失效，以及试听前后草稿/导出命令不变。
多段合并专项覆盖显式音频/片摘要、乱序片排序、空隙、零段、空文本、不同来源、
重叠、片内越界、翻译拒绝、无覆盖输出，以及“真实 CLI 合并 → 现有 prepare/template
→ 现有 SRT”中第二段落在正确全局秒数。
音轨准备专项使用真实双音轨 MKV、单音轨 WAV 和数字零/单样本混合 WAV，覆盖全局流索引 0、第二轨实际采样、
原容器 1.25 秒起点归一化、精确帧切片、单样本尾片、发布后清单路径和从非夹具目录
直接消费原样清单；另覆盖只跳过全零片的 whisper 清单、全零无合并输入、缺片阻止
合并、重复目标、取消和 RF64 明确拒绝。
真实听感、浏览器文件
选择器和最终视觉由用户在前台确认。

## 边界

这是离线审阅/导出工具，不是自动转写、模型或产品 UI。它不读取个人音频，不写入原目录
旁车文件，也不把浏览器下载行为描述为产品持久化。
