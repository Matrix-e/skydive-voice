# 开发与复现

使用 Windows x64 和 .NET Framework 4.8，源码兼容 C# 5。构建列表在 [build.cmd](../build.cmd)。默认 `SV_MODULES=both`，请保留默认值以构建发布版。程序运行时的相对路径以可执行文件所在目录为准。

## 数据流

1. [OverlaySource](../src/OverlaySource.cs) 验证独立标注窗口的身份和布局。布局异常时只复查元数据，默认间隔缩短至 200 毫秒。重新合格后，约 100 毫秒再复查一次完整图层集合。持续无法验证时不会取图。
2. [WindowCapture](../src/WindowCapture.cs) 只为已验证的窗口创建捕获会话。[CaptionPixels](../src/CaptionPixels.cs) 在透明图层中查找单个可分离的标注。待帧、全透明、内容不明是三种不同状态。捕获被拒绝或系统关闭时，不自动重开同一来源。
3. [CaptionOcr](../src/CaptionOcr.cs) 组合 [Windows OCR](../parallel/ocr/WindowsOcr.cs) 和[小字复核](../parallel/ocr-next/SmallTextOcr.cs)。[OverlayReader](../src/OverlayReader.cs) 在识别后、提交前和播放期间复核来源，失去确认后取消并丢弃队列。
4. [ReadingTracker](../parallel/speech/ReadingTracker.cs) 对稳定文本做增量去重。默认轮询间隔为 650 毫秒，需两次稳定观察。被取消的内容只有在重新稳定后才可能从该段开头重试。
5. [语音目录](../src/KokoroSpeech.cs) 默认只使用 [Windows 系统语音](../parallel/speech-next/WindowsSpeech.cs)。[窗口](../src/VoiceWindow.cs) 区分监控状态、请求、完成、取消与失败。完成只表示引擎成功返回。

`parallel` 中的实现是默认构建的一部分。旧版手工选区界面只用于回归测试。实验性 `kokoro/worker.py` 需要额外的本地运行时、数据文件和自检结果，常规构建不会安装或下载它们。

## 测试边界

| 命令 | 用途 |
| --- | --- |
| `test.cmd --window` | 模拟界面和键盘事件，检查 15 种状态、四档缩放，输出仅含测试窗口的预览 |
| `test.cmd --core` | 模拟双屏、身份拒绝、重连、去重、暂停、停止、托盘及设置 |
| `test.cmd --restart` | 四个测试进程，用独立临时配置核对重启行为 |
| `test.cmd --devices` | 列出本机 OCR 语言和语音 |
| `test.cmd --layout` | 模拟布局间歇恢复，加用本机 OCR 和 Yaoyao 向内存合成，依赖该音色 |
| `test.cmd --panels` | 离屏样本、不同字号和背景，需中文 OCR |

**有声手动验收**使用 `sample-check.cmd`。先退出主程序，清除其他标注，确认只会出现自造测试内容。输入期望短句并按 Y 后才检查真实独立图层。程序会逐字对比，匹配时可能出声。按 Esc 结束。手动工具的期望句过滤仅用于验收，主程序没有预设句子。

请勿用放宽包身份、遮挡校验、关闭系统边框或增加整屏捕获的方式解决兼容问题。提交改动时请附上能在离屏复现的最小样本。
