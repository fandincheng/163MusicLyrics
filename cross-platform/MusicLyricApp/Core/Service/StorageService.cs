using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MusicLyricApp.Core.Utils;
using MusicLyricApp.Models;
using MusicLyricApp.ViewModels;
using NLog;

namespace MusicLyricApp.Core.Service;

public class StorageService : IStorageService
{
    private ISearchService _searchService;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    /// <summary>
    /// 待转换项：音频原始文件已下载到临时路径，等待批量 ffmpeg 转换。
    /// </summary>
    private sealed class PendingConvertItem
    {
        public string TempPath { get; init; } = "";
        public string? MediaType { get; init; }
        public string Url { get; init; } = "";
        public string BaseName { get; init; } = "";
        public SaveVo SaveVo { get; init; } = null!;
    }
    
    public void SetSearchService(ISearchService searchService)
    {
        _searchService = searchService;
    }

    public SettingBean ReadAppConfig()
    {
        SettingBean setting;
        if (File.Exists(Constants.GetConfigFilePath()))
        {
            var text = File.ReadAllText(Constants.GetConfigFilePath());
            setting = text.ToEntity<SettingBean>();
        }
        else
        {
            setting = new SettingBean();
        }

        LocalSongCacheService.EnsureConfigDefaults(setting);
        return setting;
    }

    public void SaveConfig(SettingBean settingBean)
    {
        var path = Constants.GetConfigFilePath();
        File.WriteAllText(path, settingBean.ToJson(), Encoding.UTF8);
        _logger.Info("Save config into {Path}", path);
    }

    public Task<string> SaveResult(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        switch (searchResult.SaveVoMap.Count)
        {
            case 0:
                throw new MusicLyricException(ErrorMsgConst.MUST_SEARCH_BEFORE_SAVE);
            case 1:
                return SaveSingleResult(searchResult, settingBean, windowProvider);
            default:
                return SaveBatchResult(searchResult, settingBean, windowProvider);
        }
    }

    public string SaveSongLink(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        var musicApi = _searchService.GetMusicApi(settingBean.Param.SearchSource);

        switch (searchResult.SaveVoMap.Count)
        {
            case 0:
                throw new MusicLyricException(ErrorMsgConst.MUST_SEARCH_BEFORE_GET_SONG_URL);
            case 1:
                var link = musicApi.GetSongLink(searchResult.SaveVoMap.Keys.First());
                if (link.IsSuccess())
                {
                    windowProvider.SetTextAsync(link.Data);
                    return ErrorMsgConst.SONG_URL_GET_SUCCESS;
                }
                else
                {
                    return link.ErrorMsg;
                }
            default:
                var csv = new CsvBean();
                csv.AddColumn("id");
                csv.AddColumn("songLink");

                foreach (var songId in searchResult.SaveVoMap.Values.Select(saveVo => saveVo.SongVo.DisplayId))
                {
                    csv.AddData(songId);
                    csv.AddData(musicApi.GetSongLink(songId).Data);
                    csv.NextLine();
                }

                searchResult.ResetConsoleOutput(csv.ToString());

                return ErrorMsgConst.SUCCESS;
        }
    }

    public string SaveSongPic(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        switch (searchResult.SaveVoMap.Count)
        {
            case 0:
                throw new MusicLyricException(ErrorMsgConst.MUST_SEARCH_BEFORE_GET_SONG_PIC);
            case 1:
                var pic = searchResult.SaveVoMap.Values.First().SongVo.Pics;
                if (string.IsNullOrWhiteSpace(pic))
                {
                    return ErrorMsgConst.SONG_PIC_GET_FAILED;
                }
                else
                {
                    windowProvider.SetTextAsync(pic);
                    return ErrorMsgConst.SONG_PIC_GET_SUCCESS;
                }
            default:
                var csv = new CsvBean();
                csv.AddColumn("id");
                csv.AddColumn("picLink");

                foreach (var saveVo in searchResult.SaveVoMap.Values)
                {
                    csv.AddData(saveVo.SongVo.DisplayId);
                    csv.AddData(saveVo.SongVo.Pics);
                    csv.NextLine();
                }

                searchResult.ResetConsoleOutput(csv.ToString());

                return ErrorMsgConst.SUCCESS;
        }
    }

    public async Task<string> DownloadSongLink(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        if (searchResult.SaveVoMap.Count == 0)
        {
            throw new MusicLyricException(ErrorMsgConst.MUST_SEARCH_BEFORE_GET_SONG_URL);
        }

        var saveVo = searchResult.SaveVoMap.Values.First();
        var link = searchResult.SongLink;
        if (string.IsNullOrWhiteSpace(link))
        {
            var musicApi = _searchService.GetMusicApi(settingBean.Param.SearchSource);
            var linkResult = musicApi.GetSongLink(saveVo.SongVo.DisplayId);
            if (!linkResult.IsSuccess())
            {
                throw new MusicLyricException(linkResult.ErrorMsg);
            }

            link = linkResult.Data;
        }

        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);
        var baseName = GetSafeFileStem(saveVo.SongVo.Name);

        var (tempPath, mediaType) = await DownloadAudioRawAsync(link);

        var folderPath = folder.Path?.LocalPath;
        if (settingBean.Config.AudioConvertEnabled && !string.IsNullOrWhiteSpace(folderPath))
        {
            // 启用转码：构造待转换项并立即转换（单首下载，立即转换不影响速度）
            var pending = new PendingConvertItem
            {
                TempPath = tempPath,
                MediaType = mediaType,
                Url = link,
                BaseName = baseName,
                SaveVo = saveVo
            };
            await ConvertPendingAsync(pending, folder, settingBean);
        }
        else
        {
            // 未启用转码：直接保存原始格式
            await SaveRawAudioAsync(tempPath, mediaType, link, baseName, folder, settingBean);
            try { File.Delete(tempPath); } catch { }
        }

        return "歌曲音频已保存";
    }

    public async Task<string> DownloadSongPic(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        if (searchResult.SaveVoMap.Count == 0)
        {
            throw new MusicLyricException(ErrorMsgConst.MUST_SEARCH_BEFORE_GET_SONG_PIC);
        }

        var saveVo = searchResult.SaveVoMap.Values.First();
        if (string.IsNullOrWhiteSpace(saveVo.SongVo.Pics))
        {
            throw new MusicLyricException(ErrorMsgConst.SONG_PIC_GET_FAILED);
        }

        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);
        var ext = GetImageExt(saveVo.SongVo.Pics);
        var file = await CreateOutputFileAsync(folder, $"{GetSafeFileStem(saveVo.SongVo.Name)}-cover.{ext}", settingBean);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var bytes = await NetworkClientFactory.SharedHttpClient.GetByteArrayAsync(saveVo.SongVo.Pics, cts.Token);
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();

        return "歌曲封面已保存";
    }

    private async Task<string> SaveSingleResult(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        var saveVo = searchResult.SaveVoMap.Values.First();
        var preCheck = IsSkipStorage(saveVo, settingBean);

        if (preCheck != ErrorMsgConst.SUCCESS)
        {
            throw new MusicLyricException(preCheck);
        }

        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);
        await WriteToFile(folder, saveVo, settingBean);

        // 下载阶段：写 lrc 后下载封面+音频原始文件，启用转码时返回待转换项
        var pending = await DownloadExtraResourcesAsync(saveVo, settingBean, folder);

        // 单首保存：下载完成后立即转换（仅一首，不会慢）
        if (pending != null)
        {
            await ConvertPendingAsync(pending, folder, settingBean);
        }

        return string.Format(ErrorMsgConst.SAVE_COMPLETE, 1, 0);
    }

    private async Task<string> SaveBatchResult(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);

        var skipRes = new Dictionary<string, string>();
        var successRes = new HashSet<string>();

        // ===== 阶段一：全部下载（写 lrc + 封面 + 音频原始文件），不做 ffmpeg 转换 =====
        var pendingConverts = new List<PendingConvertItem>();

        foreach (var saveVo in searchResult.SaveVoMap.Values)
        {
            var resKey = $"{saveVo.SongVo.DisplayId}[{saveVo.SongVo.Name}]";

            var preCheck = IsSkipStorage(saveVo, settingBean);

            if (preCheck != ErrorMsgConst.SUCCESS)
            {
                skipRes[resKey] = preCheck;
                continue;
            }

            await WriteToFile(folder, saveVo, settingBean);

            // 单首下载失败不中断整体批量任务，记录后继续
            PendingConvertItem? pending = null;
            try
            {
                pending = await DownloadExtraResourcesAsync(saveVo, settingBean, folder);
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Download extra resources failed, songId={SongId}", saveVo.SongVo.DisplayId);
            }

            if (pending != null)
            {
                pendingConverts.Add(pending);
            }

            successRes.Add(resKey);
        }

        // ===== 阶段二：全部下载完成后，批量 ffmpeg 转换 =====
        foreach (var pending in pendingConverts)
        {
            try
            {
                await ConvertPendingAsync(pending, folder, settingBean);
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Batch convert failed, songId={SongId}", pending.SaveVo.SongVo.DisplayId);
            }
        }

        searchResult.ResetConsoleOutput(RenderUtils.RenderStorageResult(skipRes, successRes));

        return string.Format(ErrorMsgConst.SAVE_COMPLETE, successRes.Count, skipRes.Count);
    }

    /// <summary>
    /// 下载阶段：获取直链 → 并行下载封面和音频原始文件。
    /// 若启用了音频转码，返回 PendingConvertItem（临时文件保留，等待批量转换）；
    /// 若未启用转码，直接保存原始格式并返回 null。
    /// </summary>
    private async Task<PendingConvertItem?> DownloadExtraResourcesAsync(
        SaveVo saveVo, SettingBean settingBean, IStorageFolder folder)
    {
        if (!settingBean.Config.DownloadCoverAndSongLinkOnSave || _searchService == null)
        {
            return null;
        }

        var baseName = GlobalUtils.GetOutputName(saveVo, settingBean.Config.OutputFileNameFormat,
            settingBean.Config.SingerSeparator, settingBean.Config.SingerCountLimit);

        var folderPath = folder.Path?.LocalPath;
        var canConvert = settingBean.Config.AudioConvertEnabled && !string.IsNullOrWhiteSpace(folderPath);

        // 先获取试听直链
        string? songLink = null;
        try
        {
            var musicApi = _searchService.GetMusicApi(saveVo.LyricVo.SearchSource);
            var linkResult = await Task.Run(() => musicApi.GetSongLink(saveVo.SongVo.DisplayId));
            if (linkResult.IsSuccess() && !string.IsNullOrWhiteSpace(linkResult.Data))
            {
                songLink = linkResult.Data;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Get song link on save failed, songId={SongId}", saveVo.SongVo.DisplayId);
        }

        // 并行下载封面和音频原始文件
        var coverTask = Task.CompletedTask;
        if (!string.IsNullOrWhiteSpace(saveVo.SongVo.Pics))
        {
            coverTask = DownloadCoverAsync(saveVo.SongVo.Pics, baseName, folder, settingBean, saveVo.SongVo.DisplayId);
        }

        Task<(string tempPath, string? mediaType)>? rawTask = null;
        if (!string.IsNullOrWhiteSpace(songLink))
        {
            rawTask = DownloadAudioRawAsync(songLink);
        }

        // 等待下载完成；单个下载失败不抛出，记录日志后返回 null
        try
        {
            await Task.WhenAll(coverTask, rawTask ?? Task.CompletedTask);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Download audio on save failed, songId={SongId}", saveVo.SongVo.DisplayId);
            return null;
        }

        if (rawTask == null || rawTask.IsFaulted)
        {
            return null;
        }

        var (tempPath, mediaType) = await rawTask;

        if (canConvert)
        {
            // 启用转码：保留临时文件，返回待转换项，由调用方在全部下载完成后批量转换
            return new PendingConvertItem
            {
                TempPath = tempPath,
                MediaType = mediaType,
                Url = songLink!,
                BaseName = baseName,
                SaveVo = saveVo
            };
        }

        // 未启用转码：直接保存原始格式
        await SaveRawAudioAsync(tempPath, mediaType, songLink!, baseName, folder, settingBean);
        return null;
    }

    /// <summary>
    /// 转换阶段：对待转换项执行 ffmpeg 转码（写入元数据+封面），失败回退为原始格式。
    /// 输出文件名与 lrc 主文件名保持一致（同一 baseName + 目标扩展名），冲突时自动加后缀。
    /// </summary>
    private async Task ConvertPendingAsync(PendingConvertItem item, IStorageFolder folder, SettingBean settingBean)
    {
        var folderPath = folder.Path?.LocalPath;
        var config = settingBean.Config;

        try
        {
            var outputExt = config.AudioConvertFormat == AudioConvertFormatEnum.FLAC ? "flac" : "mp3";
            var outputPath = ResolveOutputFilePath(folderPath!, $"{item.BaseName}.{outputExt}", settingBean);

            // 封面：下载阶段已保存到同目录，直接复用
            string? coverPath = null;
            if (!string.IsNullOrWhiteSpace(item.SaveVo.SongVo.Pics))
            {
                var coverExt = GetImageExt(item.SaveVo.SongVo.Pics);
                var candidate = Path.Combine(folderPath!, $"{item.BaseName}-cover.{coverExt}");
                if (File.Exists(candidate))
                {
                    coverPath = candidate;
                }
            }

            var ok = AudioConvertService.ConvertAndTag(
                item.TempPath, outputPath, item.SaveVo.SongVo, coverPath, config,
                config.SingerSeparator);

            if (ok)
            {
                return;
            }

            _logger.Warn("Audio convert failed, fallback to raw save, songId={SongId}",
                item.SaveVo.SongVo.DisplayId);

            // 回退：保存原始格式
            await SaveRawAudioAsync(item.TempPath, item.MediaType, item.Url, item.BaseName, folder, settingBean);
        }
        finally
        {
            try
            {
                File.Delete(item.TempPath);
            }
            catch
            {
                // 忽略临时文件清理失败
            }
        }
    }

    /// <summary>
    /// 将临时音频文件以原始格式保存到输出目录（未启用转码或转码失败回退时使用）。
    /// </summary>
    private async Task SaveRawAudioAsync(string tempAudio, string? mediaType, string url,
        string baseName, IStorageFolder folder, SettingBean settingBean)
    {
        var rawExt = ResolveAudioExt(url, mediaType);
        var rawFile = await CreateOutputFileAsync(folder, $"{baseName}.{rawExt}", settingBean);
        await using var rawOutput = await rawFile.OpenWriteAsync();
        await using var rawInput = new FileStream(tempAudio, FileMode.Open, FileAccess.Read);
        await rawInput.CopyToAsync(rawOutput);
        await rawOutput.FlushAsync();
    }

    private async Task DownloadCoverAsync(string picUrl, string baseName, IStorageFolder folder,
        SettingBean settingBean, string songId)
    {
        try
        {
            var ext = GetImageExt(picUrl);
            var file = await CreateOutputFileAsync(folder, $"{baseName}-cover.{ext}", settingBean);

            // 独立 CancellationToken 控制单次超时，避免影响共享 HttpClient
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var bytes = await NetworkClientFactory.SharedHttpClient.GetByteArrayAsync(picUrl, cts.Token);

            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Download cover on save failed, songId={SongId}", songId);
        }
    }

    /// <summary>
    /// 下载音频到临时文件，返回临时路径和 Content-Type。
    /// 使用独立 CancellationToken(120s) + 重试 2 次，单个请求超时不影响其他请求。
    /// </summary>
    private async Task<(string tempPath, string? mediaType)> DownloadAudioRawAsync(string url)
    {
        Exception? lastEx = null;

        for (var attempt = 0; attempt <= 2; attempt++)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                using var resp = await NetworkClientFactory.SharedHttpClient.GetAsync(url, cts.Token);
                resp.EnsureSuccessStatusCode();

                var mediaType = resp.Content.Headers.ContentType?.MediaType;
                var tempAudio = Path.GetTempFileName();

                await using (var fs = new FileStream(tempAudio, FileMode.Create, FileAccess.Write))
                {
                    await using var input = await resp.Content.ReadAsStreamAsync(cts.Token);
                    await input.CopyToAsync(fs, cts.Token);
                }

                return (tempAudio, mediaType);
            }
            catch (Exception ex) when (
                ex is TaskCanceledException ||
                ex is OperationCanceledException ||
                ex is HttpRequestException)
            {
                lastEx = ex;
                if (attempt < 2)
                {
                    await Task.Delay(500 * (attempt + 1));
                }
            }
        }

        throw lastEx!;
    }

    private static string IsSkipStorage(SaveVo saveVo, SettingBean settingBean)
    {
        // 没有歌词内容
        if (saveVo.LyricVo.IsEmpty())
        {
            return ErrorMsgConst.LRC_NOT_EXIST;
        }

        // 纯音乐跳过
        if (saveVo.LyricVo.IsPureMusic() && settingBean.Config.IgnorePureMusicInSave)
        {
            return ErrorMsgConst.PURE_MUSIC_IGNORE_SAVE;
        }

        return ErrorMsgConst.SUCCESS;
    }

    public async Task<IStorageFolder> SelectFolderAndRememberAsync(SettingBean settingBean, IWindowProvider windowProvider)
    {
        var folder = await PickFolderAsync(windowProvider);
        RememberFolder(settingBean, folder);
        return folder;
    }

    private async Task<IStorageFolder> ResolveSaveFolderAsync(SettingBean settingBean, IWindowProvider windowProvider)
    {
        var cached = await TryGetRememberedFolderAsync(settingBean, windowProvider);
        if (cached != null)
        {
            return cached;
        }

        var picked = await PickFolderAsync(windowProvider);
        RememberFolder(settingBean, picked);
        return picked;
    }

    private async Task<IStorageFolder?> TryGetRememberedFolderAsync(SettingBean settingBean, IWindowProvider windowProvider)
    {
        var path = settingBean.Config.LastSaveFolderPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return await windowProvider.TryGetFolderFromPathAsync(path);
    }

    private static async Task<IStorageFolder> PickFolderAsync(IWindowProvider windowProvider)
    {
        var folders = await windowProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择保存目录",
            AllowMultiple = false
        });

        if (folders.Count == 0)
            throw new MusicLyricException(ErrorMsgConst.STORAGE_FOLDER_ERROR);

        return folders[0];
    }

    private void RememberFolder(SettingBean settingBean, IStorageFolder folder)
    {
        var path = folder.Path?.LocalPath ?? folder.Path?.ToString();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        settingBean.Config.LastSaveFolderPath = path;
        SaveConfig(settingBean);
    }

    private static string GetSafeFileStem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "song";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static string GetImageExt(string url)
    {
        var lower = url.ToLowerInvariant();
        if (lower.Contains(".png")) return "png";
        if (lower.Contains(".webp")) return "webp";
        if (lower.Contains(".bmp")) return "bmp";
        return "jpg";
    }

    private static string ResolveAudioExt(string url, string? mediaType)
    {
        var lower = url.ToLowerInvariant();
        if (lower.Contains(".flac")) return "flac";
        if (lower.Contains(".wav")) return "wav";
        if (lower.Contains(".m4a")) return "m4a";
        if (lower.Contains(".aac")) return "aac";
        if (lower.Contains(".ogg")) return "ogg";
        if (lower.Contains(".mp3")) return "mp3";

        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return "mp3";
        }

        return mediaType.ToLowerInvariant() switch
        {
            "audio/flac" => "flac",
            "audio/wav" or "audio/x-wav" => "wav",
            "audio/mp4" => "m4a",
            "audio/aac" => "aac",
            "audio/ogg" => "ogg",
            "audio/mpeg" => "mp3",
            _ => "mp3"
        };
    }

    /// <summary>
    /// 根据同名文件策略解析物理输出路径（不创建文件）。
    /// </summary>
    private static string ResolveOutputFilePath(string folderPath, string desiredFileName, SettingBean settingBean)
    {
        if (settingBean.Config.FileConflictStrategy == FileConflictStrategyEnum.OVERWRITE)
        {
            return Path.Combine(folderPath, desiredFileName);
        }

        var desiredPath = Path.Combine(folderPath, desiredFileName);
        if (!File.Exists(desiredPath))
        {
            return desiredPath;
        }

        var stem = Path.GetFileNameWithoutExtension(desiredFileName);
        var ext = Path.GetExtension(desiredFileName);
        var suffixPattern = NormalizeSuffixPattern(settingBean.Config.FileConflictSuffixPattern);

        for (var n = 1; n <= 100000; n++)
        {
            var suffix = SanitizeSuffix(suffixPattern.Replace("{n}", n.ToString()));
            var candidate = Path.Combine(folderPath, $"{stem}{suffix}{ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return desiredPath;
    }

    private static async Task WriteToFile(IStorageFolder folder, SaveVo saveVo, SettingBean settingBean)
    {
        var extension = settingBean.Param.OutputFileFormat.ToDescription().ToLower();
        var encoding = GlobalUtils.GetEncoding(settingBean.Param.Encoding);
        var filename = GlobalUtils.GetOutputName(saveVo, settingBean.Config.OutputFileNameFormat,
            settingBean.Config.SingerSeparator, settingBean.Config.SingerCountLimit);

        var res = await LyricUtils.GetOutputContent(saveVo.LyricVo, settingBean);

        var isSingle = res.Count == 1;

        for (var i = 0; i < res.Count; i++)
        {
            var fullName = isSingle ? $"{filename}.{extension}" : $"{filename}-{i}.{extension}";
            var file = await CreateOutputFileAsync(folder, fullName, settingBean);

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, encoding);

            await writer.WriteAsync(res[i]);
            await writer.FlushAsync();
        }
    }

    private static async Task<IStorageFile> CreateOutputFileAsync(IStorageFolder folder, string desiredFileName, SettingBean settingBean)
    {
        var resolvedFileName = ResolveFileNameWithConflict(folder, desiredFileName, settingBean);
        return await folder.CreateFileAsync(resolvedFileName);
    }

    private static string ResolveFileNameWithConflict(IStorageFolder folder, string desiredFileName, SettingBean settingBean)
    {
        if (settingBean.Config.FileConflictStrategy == FileConflictStrategyEnum.OVERWRITE)
        {
            return desiredFileName;
        }

        var folderPath = folder.Path?.LocalPath;
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return desiredFileName;
        }

        var desiredPath = Path.Combine(folderPath, desiredFileName);
        if (!File.Exists(desiredPath))
        {
            return desiredFileName;
        }

        var stem = Path.GetFileNameWithoutExtension(desiredFileName);
        var ext = Path.GetExtension(desiredFileName);
        var suffixPattern = NormalizeSuffixPattern(settingBean.Config.FileConflictSuffixPattern);

        for (var n = 1; n <= 100000; n++)
        {
            var suffix = SanitizeSuffix(suffixPattern.Replace("{n}", n.ToString()));
            var candidateName = $"{stem}{suffix}{ext}";
            if (!File.Exists(Path.Combine(folderPath, candidateName)))
            {
                return candidateName;
            }
        }

        return desiredFileName;
    }

    private static string NormalizeSuffixPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return " ({n})";
        }

        return pattern.Contains("{n}") ? pattern : $"{pattern}{{n}}";
    }

    private static string SanitizeSuffix(string suffix)
    {
        if (string.IsNullOrEmpty(suffix))
        {
            return suffix;
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var invalidPattern = $"[{Regex.Escape(new string(invalidChars))}]";
        return Regex.Replace(suffix, invalidPattern, "_");
    }
}


