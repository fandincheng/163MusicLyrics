[![Release](https://img.shields.io/github/v/release/fandincheng/163MusicLyrics.svg)](https://github.com/fandincheng/163MusicLyrics/releases)
![Star](https://badgen.net/github/stars/jitwxs/163MusicLyrics)
![GitHub all releases](https://img.shields.io/github/downloads/fandincheng/163MusicLyrics/total)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](https://opensource.org/licenses/Apache-2.0)
[![Email](https://img.shields.io/badge/Email-jitwxs%40foxmail.com-brightgreen)](#)

> ### ⚠️ 二次开发版本 Secondary Development Fork
>
> 本仓库是 [jitwxs/163MusicLyrics](https://github.com/jitwxs/163MusicLyrics) 的**二次开发版本（fork）**，非原作者发布。项目创意、主体代码与版权均归上游作者 [jitwxs](https://github.com/jitwxs) 所有，遵循原项目 Apache-2.0 许可。
>
> This repository is a **secondary development fork** of [jitwxs/163MusicLyrics](https://github.com/jitwxs/163MusicLyrics), not an official release. All credit for the original project belongs to its author.
>
> **本 fork 相对上游新增 / Added in this fork**
>
> - 下载音频时写入元数据：歌名、歌手、专辑、时长、封面、发行时间 Write audio tags on download
> - 用自研 C++ 转换器（miniaudio + LAME + libFLAC）替代 ffmpeg，可导出 FLAC 或 MP3，无需任何外部可执行文件 A self-contained C++ converter replaces ffmpeg
> - 整批下载完成后统一并行转换，音频文件名与歌词一致，单首失败保留原文件、不影响整批 Convert after the batch, keep the lrc file name, isolate failures
> - 连接池复用、请求超时重试、批量并发等性能优化 Connection pooling, retries and bounded parallelism
>
> 发行版下载 [Releases](https://github.com/fandincheng/163MusicLyrics/releases) ｜ 最新代码分支 [`enhanced-v8.1`](https://github.com/fandincheng/163MusicLyrics/tree/enhanced-v8.1)
>
> 除上述改动外，其余功能、界面与上游保持一致；上游原有文档与致谢内容一并保留于下文。

# 163MusicLyrics

获取网易云音乐、QQ 音乐、汽水音乐的歌词，支持预览、编辑、翻译、格式转换和批量保存。支持 Windows、macOS 和 Linux。

Get lyrics from NetEase Cloud Music, QQ Music and Soda Music, then preview, edit, translate, convert and save them in bulk. Runs on Windows, macOS and Linux.

<p align="center">
  <img src="./images/v8_0_home.png" width="49%" alt="在线歌词 Online lyrics" />
  <img src="./images/v8_0_edit.png" width="49%" alt="编辑歌词 Editing lyrics" />
</p>
<p align="center">
  <img src="./images/v8_0_download.png" width="49%" alt="下载管理 Download manager" />
  <img src="./images/v8_0_dark.png" width="49%" alt="深色主题 Dark theme" />
</p>

### 使用文档 How To Use

[👉 8.0 使用文档 8.0 User Guide](https://github.com/jitwxs/163MusicLyrics/wiki/8.0-Guide)

### 功能 Features

**获取歌词 Getting lyrics**

- [x] 支持网易云音乐、QQ 音乐、汽水音乐三个平台 Three sources: NetEase Cloud Music, QQ Music and Soda Music
- [x] 支持单曲、专辑、歌单三种类型，可用 ID 或链接精确搜索，粘贴链接自动识别平台 Song, album and playlist; search by ID or link, and a pasted link picks its source
- [x] 支持关键字模糊搜索，结果在页面内选择 Keyword search with the results chosen in place
- [x] 支持批量搜索（逗号分隔）与文件夹扫描 Batch search (comma separated) and folder scan
- [x] 本地搜索：扫描本地音乐文件，按标签匹配歌曲并在音乐旁保存歌词 Local search: scan your music files, match them by their tags and save lyrics beside them

**处理歌词 Working with lyrics**

- [x] 歌词预览带行号与时间戳高亮，可直接编辑，支持查找替换（区分大小写、全字匹配、正则）与撤销 Preview with line numbers; edit in place with find and replace (case, whole word, regex) and undo
- [x] 原文、译文、音译、拼音等多种歌词类型，可自由组合与排序，支持交错、独立、合并三种排版 Original, translation, transliteration, pinyin and more, combined and ordered as you like, interleaved, separate or merged
- [x] 支持逐字歌词、简繁转换、自定义 LRC / SRT 时间戳格式 Word-by-word lyrics, Simplified / Traditional conversion, custom LRC and SRT timestamps
- [x] 支持百度翻译、彩云小译自动补全缺失的译文 Baidu Translate and Caiyun Xiaoyi fill in missing translations
- [x] 内置 LRC ↔ SRT 格式转换 Built-in LRC ↔ SRT conversion

**保存与管理 Saving and managing**

- [x] 下载管理：汇总搜索过的歌曲，支持筛选、批量保存，启动时自动恢复最近的缓存 Download manager: every song you searched, with filtering and bulk saving, restored from the cache at startup
- [x] 下载歌曲直链与封面，与歌词使用统一的文件名 Download the audio link and the cover, named like the lyrics
- [x] 自定义文件名模板、编码（UTF-8 / UTF-8 BOM / UTF-32 / Unicode）与同名文件处理 Custom file names, encodings and handling of existing files

**应用 The app**

- [x] 全新界面：侧边栏导航，浅色 / 深色主题 A new single-window interface with a sidebar, light and dark themes
- [x] 简体中文、繁体中文、English 三种界面语言，即时切换 Simplified Chinese, Traditional Chinese and English, switched at once
- [x] 设置中检查 Cookie 登录状态，一键打开平台网页版 Cookie sign-in state checked in settings, with the source's website one click away
- [x] 快捷键与 HTTP 代理设置 Keyboard shortcuts and HTTP proxy settings

### 下载 Downloads

进入 [GitHub Release](https://github.com/jitwxs/163MusicLyrics/releases) 页面下载最新版本，可在 [ChangeLog](https://github.com/jitwxs/163MusicLyrics/wiki/ChangeLog) 查看各版本的变更。

Download the latest version from the [GitHub Release](https://github.com/jitwxs/163MusicLyrics/releases) page; the [ChangeLog](https://github.com/jitwxs/163MusicLyrics/wiki/ChangeLog) lists the changes of each version.

| 系统 System | 文件 File |
|---|---|
| Windows 64 位 | `MusicLyricApp-<版本>-win-x64.zip` |
| Windows 32 位 | `MusicLyricApp-<版本>-win-x86.zip` |
| macOS Apple 芯片 Apple silicon | `MusicLyricApp-<版本>-osx-arm64.tar.gz` |
| macOS Intel | `MusicLyricApp-<版本>-osx-x64.tar.gz` |
| Linux x64 | `MusicLyricApp-<版本>-linux-x64.tar.gz` |

无需安装 .NET，解压即用。macOS 版未经 Apple 公证，首次打开如被拦截，请在 Finder 中右键应用选择「打开」，或在「系统设置 › 隐私与安全性」中允许。

No .NET install is needed; unpack and run. The macOS app is not notarized by Apple: if it is blocked the first time, right-click it in Finder and choose Open, or allow it in System Settings › Privacy & Security.

### 开发 Development

基于 .NET 10、[Avalonia](https://avaloniaui.net/)、[TKCode.Arc](https://github.com/AIDotNet/TKCode.Arc) 和 [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit)。编译、测试与打包见 [cross-platform/README.md](./cross-platform/README.md)。

Built with .NET 10, Avalonia, TKCode.Arc and AvaloniaEdit. See [cross-platform/README.md](./cross-platform/README.md) to build, test and package.

### Stargazers over time

<a href="https://trendshift.io/repositories/12366?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-12366" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/12366" alt="jitwxs%2F163MusicLyrics | Trendshift" width="250" height="55"/></a>

[![Star History Chart](https://api.star-history.com/chart?repos=jitwxs/163musiclyrics&type=date&legend=bottom-right)](https://www.star-history.com/?repos=jitwxs%2F163musiclyrics&type=date&legend=bottom-right)

## 二次开发说明 Fork Notes

### 与上游的关系 Relationship to upstream

| 项目 Item | 说明 |
| --- | --- |
| 上游 Upstream | [jitwxs/163MusicLyrics](https://github.com/jitwxs/163MusicLyrics)，本 fork 基线 **v8.1.0**（`91bb32e`）|
| 本仓库 This repo | [fandincheng/163MusicLyrics](https://github.com/fandincheng/163MusicLyrics)（个人二次开发，非官方）|
| 许可证 License | Apache-2.0，与上游一致；上游版权声明保留 |

分支与提交 Branches:

| 分支 Branch | 基线 Base | 内容 |
| --- | --- | --- |
| `enhanced-v8.1` | v8.1.0 | 最新定制（推荐）|
| `enhanced-v8.0` | v8.0.0 | 上一版定制存档 |
| `master` | v7.3 | 早期定制（基于 ffmpeg 方案），保留备查 |

### 改动范围 What changed

- 新增 `cross-platform/AudioConverter/`：C++ 音频转换器（源码 + 预编译 `AudioConverter.exe`），使用 miniaudio 解码、LAME 编码 MP3、libFLAC 编码 FLAC，自写 ID3v2.4 与 Vorbis comment 标签、封面内嵌。静态链接，仅依赖系统 DLL。
- 新增 `MusicLyricApp/Core/Service/AudioConvertService.cs`：批处理调度，一次进程处理整批任务，解析结果并按失败回退原文件。
- 修改 `StorageService`：下载阶段只落地临时文件，整批结束后统一转换；音频、封面与歌词共用文件名主干；单首异常隔离。
- 修改 `NetworkClientFactory`、`BaseNativeApi`、`LyricUtils`：连接池、超时重试、语言识别缓存。
- 新增 6 个设置项与三语言文案，位于「设置 → 下载与缓存 → 音频转换与元数据」，**默认全部关闭**，关闭时行为与上游完全一致。

### 构建 Build

- 运行时：.NET 10 SDK（项目 `TargetFramework` 为 `net10.0`，未改动）
- C++ 转换器：见 [`cross-platform/AudioConverter/README.md`](./cross-platform/AudioConverter/README.md)，含 Windows 交叉编译命令与依赖说明

### 已知限制 Known limitations

- 解码支持 MP3 / FLAC / WAV / OGG；m4a / AAC 源会保留原始文件（不转码、不丢歌）
- MP3 采用 CBR 编码，暂不提供 VBR 选项
- 发布包未签名，首次运行可能触发 Windows SmartScreen 提示

### 反馈 Feedback

本 fork 的问题请提交到本仓库 Issues；与定制无关的通用问题请反馈给上游项目。

### 参考 Reference

本项目部分功能借鉴以下项目 Some features of this project took reference from other projects：

- https://github.com/Binaryify/NeteaseCloudMusicApi
- https://github.com/Rain120/qq-music-api
- https://github.com/jsososo/QQMusicApi
- https://github.com/ElliottSilence/LyricCapture
- https://github.com/xmcp/QRCD
- https://github.com/ivanakcheurov/ntextcat

第三方使用介绍视频 Third party use guide videos

- https://www.bilibili.com/video/BV19R4y197on

### 捐赠 Donate

如果本项目为您带来方便，欢迎 Star 来让更多人发现和使用它。本项目为个人维护项目，不收取任何费用，如果您愿意请作者喝杯咖啡话，欢迎打赏。

If this project brings you convenience, you're welcome to star it to let more people discover and use it. This project is
maintained personally, all features are free. If you would like to treat the creator with a bottle of coke, you're welcome to donate.

如您选择打赏，记得备注您的昵称，我将不定期为您登记到  [DONATE.md](./DONATE.md) 页面中。

If you choose to donate, remember to note your nickname, I will register it to  [DONATE.md](./DONATE.md) at free time.

<div align="center">
    <img src="https://cdn.jsdelivr.net/gh/jitwxs/cdn/blog/configuration/alipay_donate_full.jpg" height="200" style="float:left;margin-right:20px;margin-left: 310px">
    <img src="https://cdn.jsdelivr.net/gh/jitwxs/cdn/blog/configuration/wechat_donate_full.jpg" height="200" style="float:left">
</div>
