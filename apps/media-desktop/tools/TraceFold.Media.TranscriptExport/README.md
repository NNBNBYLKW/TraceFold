# TraceFold transcript export

独立、无第三方依赖的离线分段文字稿转换器。它读取调用者显式选择的一份 JSON，
输出 TXT、SRT 或 WebVTT 中的一种；不开启麦克风、不做自动转写、不读取音频，
也不接入 I0 Analysis 持久化写域或产品 UI。

同一长音频分多段运行 whisper.cpp 后，可先用 Transcript Review 下的
`WhisperSegmentTimelineMerge.mjs` 按显式 manifest 生成标准分段 JSON，再交给本工具
导出。来源音频字节身份、片偏移/长度和“操作者声明”边界由该 manifest 明确记录；
本工具仍只消费一份标准分段 JSON。

## 输入契约

```json
{
  "schemaVersion": 1,
  "segments": [
    {
      "startMs": 0,
      "endMs": 1250,
      "text": "第一句。\n第二行。"
    }
  ]
}
```

- `startMs`、`endMs` 必须是非负安全整数，满足 `startMs < endMs`。
- segment 按输入顺序排列，`startMs` 不得回退；允许重叠时间段。
- CRLF/CR 统一为 LF；只移除整段最前面和最后面“整行均为空白”的行。非空首/尾行
  自身的首尾空格与制表符、段内空白行均原样保留；纯空白文本段跳过。
- `TranscriptExport.mjs` 与 `TranscriptProofread.mjs` 共用同一行边界规范化；校对
  模板、原文比较和导出不会把非空行自身空白误当成整段可 trim 内容。
- TXT 保留段内段落空行；SRT/WebVTT 会移除纯空白行，把段内多行压成同一个 cue 内的
  连续单换行，避免空行提前终止 cue。
- TXT 使用 `[HH:MM:SS.mmm --> HH:MM:SS.mmm]` 保留时间戳分段。
- SRT 使用逗号毫秒；WebVTT 使用点毫秒和 `WEBVTT` 头。
- 字幕格式中的 `&`、`<`、`>` 会转义，TXT 保持字面文字。
- 输出文件必须尚不存在；写入使用同目录唯一暂存文件和无覆盖发布。并发创建同一目标时
  只有先发布者保留完整字节，落败者只清理自己的暂存文件，绝不删除已发布目标。

## 命令

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptExport/TranscriptExport.mjs \
  --input <absolute-segments.json> --format txt --output <absolute-new-file.txt>
```

`--format` 可选 `txt`、`srt`、`vtt`。省略 `--output` 时正文写 stdout。程序不推断
扩展名，也不自动生成三个文件；需要三格式时显式调用三次，每个目标独立拒绝覆盖。

## 人工校对后另存

校对不会改写原分段 JSON。先从原稿生成新校对模板：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptExport/TranscriptProofread.mjs \
  --input <absolute-source-segments.json> \
  --template <absolute-new-corrections.json>
```

模板绑定原文件 SHA-256，并为每段保留 `segmentIndex`、原始起止时间、`expectedText`
和可编辑的 `correctedText`。用户只修改 `correctedText`；不要修改来源摘要或
`expected*` 字段。随后另存校正分段：

```text
node apps/media-desktop/tools/TraceFold.Media.TranscriptExport/TranscriptProofread.mjs \
  --input <absolute-source-segments.json> \
  --corrections <absolute-corrections.json> \
  --output <absolute-new-corrected-segments.json>
```

应用阶段重新核对原文件 SHA、每段索引、时间、原文和重复索引；任何不符均拒绝，且不创建
目标。校正输出保留原段顺序和时间，只替换文本，并附带 `proofreading.sourceSha256`
及修订计数。随后把校正 JSON 交给上述 `TranscriptExport.mjs` 导出 TXT/SRT/VTT。
模板、校正 JSON 和导出文件都必须是不存在的新路径；原稿只读。

真实合成回归：

```text
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptExport/tests/transcript-export.test.mjs \
  <absolute-fixture-directory>
node --experimental-vm-modules apps/media-desktop/tools/TraceFold.Media.TranscriptExport/tests/transcript-proofread.test.mjs \
  <absolute-new-fixture-directory>
```

测试覆盖中文、多行、内部空白行、制表符、CRLF、全空白、Unicode、毫秒、跨小时、
非法时间、字幕标记转义、已有目标拒绝覆盖、并发同目标发布和失败不创建目标；长前导
空白行的索引扫描实现与旧逐行 `shift` 实现的 TXT/SRT/VTT 字节一致。它是离线文本转换
工具，不证明自动转写、音频处理或产品分析能力已完成。
