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
> **本分支基准 Base: 上游 v7.3**（`master` 为早期定制，音频转换仍调用 ffmpeg）。后续版本改用自研 C++ 转换器、无需 ffmpeg：
>
> - 最新定制代码 [`enhanced-v8.1`](https://github.com/fandincheng/163MusicLyrics/tree/enhanced-v8.1)（基于上游 v8.1.0）
> - 上一版存档 [`enhanced-v8.0`](https://github.com/fandincheng/163MusicLyrics/tree/enhanced-v8.0)（基于上游 v8.0.0）
> - 发行版下载 [Releases](https://github.com/fandincheng/163MusicLyrics/releases)
>
> 两版共同的新增能力 / Added in this fork：下载音频写入元数据（歌名、歌手、专辑、时长、封面、发行时间）；`enhanced-v8.x` 另以自研 C++ 转换器（miniaudio + LAME + libFLAC）替代 ffmpeg，可导出 FLAC / MP3；整批下载完成后统一并行转换，音频与歌词同名，单首失败不影响整批；连接池复用、超时重试、批量并发等性能优化。
>
> 除上述改动外，其余功能、界面与上游保持一致；上游原有文档与致谢内容一并保留于下文。

### How To Use

[👉163MusicLyrics User Guide](https://github.com/jitwxs/163MusicLyrics/wiki)

- [x] 支持网易云音乐、QQ音乐两家音乐提供商 Two providers: NetEase Cloud Music and QQ Music are supported
- [x] 支持单曲、专辑、歌单三种查询类别，ID 与链接精确查询 Support 3 search types: Song, Album, Playlist; search by ID or full URL for precise queries
- [x] 支持关键字模糊查询并提供结果选择窗口 Keyword-based fuzzy search with selectable result list
- [x] 支持批量查询与目录扫描批量导入 Support batch search and drive/folder scan input
- [x] 支持歌词结果保存与批量保存管理 Save lyrics results and manage batch saving
- [x] 支持自动获取并下载歌曲试听直链 Support retrieving and downloading preview song links
- [x] 支持歌曲直链在线播放与进度控制 In-app playback of preview links with progress control
- [x] 支持下载歌曲封面图片 Support downloading song cover images
- [x] 支持歌词格式转换（LRC <-> SRT）Built-in LRC <-> SRT format conversion
- [x] 支持多种歌词组织与渲染（原文/译文组合）Support multiple original/translated lyrics compositions
- [x] 支持百度翻译、彩云小译自动翻译歌词 Support Baidu Translate and CaiYun Translate APIs
- [x] 支持本地缓存（歌词与直链）Support local cache for lyrics and song links
- [x] 支持应用设置与主题切换 App settings with theme switching

### Downloads

进入 [GitHub Release](https://github.com/jitwxs/163MusicLyrics/releases)
页下载最新版本即可，您可点击 [ChangeLog](https://github.com/jitwxs/163MusicLyrics/wiki/ChangeLog) 查看不同版本的变更。

Enter the [Github Release](https://github.com/jitwxs/163musiclyrics/releses) page to download the latest version, you can
click on [Changelog](https://github.com/jitwxs/163musiclyrics/wiki/changelog) to view the changes in different versions.

<p align="center">
  <img src="./images/v7_3_home.png" width="32%" />
  <img src="./images/v7_3_search.png" width="32%" />
  <img src="./images/v7_3_download.png" width="32%" />
</p>

### Contribution

您可访问 [163MusicLyrics Projects](https://github.com/users/jitwxs/projects/1) 了解项目当前阶段的工作计划，如您愿意在其中贡献力量，您可以：

- 将您的想法或发现的 bug 填写在 [issuses](https://github.com/jitwxs/163MusicLyrics/issues) 中，我将不定期的进行处理
- Fork 项目，并提交您的 pull requests

You can access [163MusiclyRics Projects](https://github.com/Users/jitwxs/projects/1) to learn about the current state of
the project, if you are willing to contribute, you can:

- Write feature suggestions or bug reports to [Issuses](https://github.com/jitwxs/163musiclyrics/issues), I will deal with it sometimes
- Fork the project, and submit your pull requests

### Stargazers over time

[![Stargazers over time](https://starchart.cc/jitwxs/163MusicLyrics.svg)](https://starchart.cc/jitwxs/163MusicLyrics)

## 二次开发说明 Fork Notes

本仓库为个人二次开发版本，`master` 基于上游 **v7.3**，非官方发布，版权归上游作者，遵循 Apache-2.0。

本分支（v7.3 基线）的改动：下载音频时写入歌名 / 歌手 / 专辑 / 时长 / 封面 / 发行时间；音频转码通过 ffmpeg 完成；整批下载完成后统一转换、音频与歌词同名、单首失败隔离；连接池与批量并行等性能优化。相关设置默认关闭，关闭时行为与上游一致。

更新版本（无需 ffmpeg，改用自研 C++ 转换器）见 [`enhanced-v8.1`](https://github.com/fandincheng/163MusicLyrics/tree/enhanced-v8.1)。

### Reference

本项目部分功能借鉴以下项目 Some features of this project took reference from other projects：

- https://github.com/Binaryify/NeteaseCloudMusicApi
- https://github.com/Rain120/qq-music-api
- https://github.com/jsososo/QQMusicApi
- https://github.com/ElliottSilence/LyricCapture
- https://github.com/xmcp/QRCD
- https://github.com/ivanakcheurov/ntextcat

第三方使用介绍视频 Third party use guide videos

- https://www.bilibili.com/video/BV19R4y197on

### Donate

如果本项目为您带来方便，欢迎 Star 来让更多人发现和使用它。本项目为个人维护项目，不收取任何费用，如果您愿意请作者喝杯咖啡话，欢迎打赏。

If this project brings you convenience, you're welcome to star it to let more people discover and use it. This project is
maintained personally, all features are free. If you would like to treat the creator with a bottle of coke, you're welcome to donate.

如您选择打赏，记得备注您的昵称，我将不定期为您登记到  [DONATE.md](./DONATE.md) 页面中。

If you choose to donate, remember to note your nickname, I will register it to  [DONATE.md](./DONATE.md) at free time.

<div align="center">
    <img src="https://cdn.jsdelivr.net/gh/jitwxs/cdn/blog/configuration/alipay_donate_full.jpg" height="200" style="float:left;margin-right:20px;margin-left: 310px">
    <img src="https://cdn.jsdelivr.net/gh/jitwxs/cdn/blog/configuration/wechat_donate_full.jpg" height="200" style="float:left">
</div>

最后，感谢 JetBrains 为开源项目提供免费的 IDE 支持。

Lastly, thanks to JetBrains for sponsoring the IDE for open-sources project.

![Rider logo](https://resources.jetbrains.com/storage/products/company/brand/logos/Rider_icon.svg)
