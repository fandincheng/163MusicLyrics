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
using MusicLyricApp.Core.Service.Music;
using MusicLyricApp.Core.Utils;
using MusicLyricApp.Core.Localization;
using MusicLyricApp.Models;
using MusicLyricApp.ViewModels;
using NLog;

namespace MusicLyricApp.Core.Service;

public class StorageService : IStorageService
{
    private readonly Func<string> _configPath;
    private readonly Func<int, HttpClient> _httpClientFactory;

    public StorageService(Func<string>? configPath = null, Func<int, HttpClient>? httpClientFactory = null)
    {
        _configPath = configPath ?? Constants.GetConfigFilePath;
        _httpClientFactory = httpClientFactory ?? NetworkClientFactory.CreateHttpClient;
    }
    private ISearchService? _searchService;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    
    public void SetSearchService(ISearchService searchService)
    {
        _searchService = searchService;
    }

    public SettingBean ReadAppConfig()
    {
        SettingBean setting;
        if (File.Exists(_configPath()))
        {
            var text = File.ReadAllText(_configPath());
            setting = text.ToEntity<SettingBean>();
        }
        else
        {
            setting = new SettingBean();
        }

        LocalSongCacheService.EnsureConfigDefaults(setting);
        return setting;
    }

    private HttpClient CreateHttpClient(int timeoutSeconds = 120)
    {
        return _httpClientFactory(timeoutSeconds);
    }

    public void SaveConfig(SettingBean settingBean)
    {
        var path = _configPath();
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
        // Each song's own source: the source picked on the page may differ (a pasted link names its source).
        var searchService = _searchService ?? throw new InvalidOperationException("Search service has not been configured.");
        IMusicApi ApiOf(SaveVo saveVo) => searchService.GetMusicApi(saveVo.LyricVo.SearchSource);

        switch (searchResult.SaveVoMap.Count)
        {
            case 0:
                throw new MusicLyricException(ErrorMsgConst.MUST_SEARCH_BEFORE_GET_SONG_URL);
            case 1:
                var (songKey, single) = searchResult.SaveVoMap.First();
                var link = ApiOf(single).GetSongLink(songKey);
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

                foreach (var saveVo in searchResult.SaveVoMap.Values)
                {
                    var songId = saveVo.SongVo.DisplayId;
                    csv.AddData(songId);
                    // A song without a link (VIP only, delisted) leaves its cell empty instead of ending the export.
                    var songLink = ApiOf(saveVo).GetSongLink(songId);
                    csv.AddData(songLink.IsSuccess() ? songLink.Data : "");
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
            // The song's own source: the source picked on the page may have changed since the search.
            var musicApi = (_searchService ?? throw new InvalidOperationException("Search service has not been configured."))
                .GetMusicApi(saveVo.LyricVo.SearchSource);
            var linkResult = musicApi.GetSongLink(saveVo.SongVo.DisplayId);
            if (!linkResult.IsSuccess())
            {
                throw new MusicLyricException(linkResult.ErrorMsg);
            }

            link = linkResult.Data;
        }

        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);
        using var client = CreateHttpClient();
        using var resp = await client.GetAsync(link);
        resp.EnsureSuccessStatusCode();

        var stem = OutputStem(saveVo, settingBean);
        var sourceExt = ResolveAudioExt(link, resp.Content.Headers.ContentType?.MediaType);
        var convert = settingBean.Config.AudioConvertEnabled;
        var metadata = settingBean.Config.AudioWriteMetadata;

        if (!convert && !metadata)
        {
            var file = await CreateOutputFileAsync(folder, $"{stem}.{sourceExt}", settingBean);
            await using var output = await file.OpenWriteAsync();
            await using var input = await resp.Content.ReadAsStreamAsync();
            await input.CopyToAsync(output);
            await output.FlushAsync();

            return LocalizationService.Get("Status.Storage.AudioSaved");
        }

        // Converted (or tagged) downloads are written to a temporary file first and only then moved into
        // place, so a failed conversion leaves a playable file rather than a half-written one.
        var workDir = CreateWorkDirectory();

        // Kick the cover request off before the audio body is read: the two downloads then overlap.
        var coverTask = metadata && !string.IsNullOrWhiteSpace(saveVo.SongVo.Pics)
            ? DownloadCoverToFileAsync(saveVo, workDir)
            : null;

        var tempPath = Path.Combine(workDir, $"audio{sourceExt}");
        try
        {
            await using (var output = File.Create(tempPath))
            await using (var input = await resp.Content.ReadAsStreamAsync())
            {
                await input.CopyToAsync(output);
            }

            var targetExt = TargetAudioExtension(settingBean, sourceExt);
            var targetName = ResolveFileNameWithConflict(folder, $"{stem}.{targetExt}", settingBean);
            var targetPath = folder.Path?.LocalPath != null
                ? Path.Combine(folder.Path.LocalPath!, targetName)
                : Path.Combine(workDir, targetName);

            var coverPath = coverTask == null ? "" : await coverTask;

            var job = new AudioConvertService.AudioJob
            {
                SourcePath = tempPath,
                OutputPath = targetPath,
                Format = convert ? TargetAudioFormat(settingBean) : "none",
                Quality = ConvertQuality(settingBean),
                DurationMs = (int)saveVo.SongVo.Duration,
                Title = saveVo.SongVo.Name,
                Artist = string.Join(settingBean.Config.SingerSeparator, saveVo.SongVo.Singer),
                Album = saveVo.SongVo.Album,
                Date = saveVo.SongVo.PublishDate,
                Track = "",
                Comment = "",
                CoverPath = coverPath,
                FallbackPath = folder.Path?.LocalPath != null
                    ? Path.Combine(folder.Path.LocalPath!,
                        ResolveFileNameWithConflict(folder, $"{stem}.{sourceExt}", settingBean))
                    : Path.Combine(workDir, $"{stem}.{sourceExt}")
            };

            var results = await CreateAudioService(settingBean).ConvertAsync([job]);
            if (results.Count > 0 && !results[0].Success)
            {
                throw new MusicLyricException(results[0].Error);
            }

            return LocalizationService.Get("Status.Storage.AudioSaved");
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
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
        var file = await CreateOutputFileAsync(folder, $"{OutputStem(saveVo, settingBean)}-cover.{ext}", settingBean);

        using var client = CreateHttpClient();
        var bytes = await client.GetByteArrayAsync(saveVo.SongVo.Pics);
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();

        return LocalizationService.Get("Status.Storage.CoverSaved");
    }

    private async Task<string> SaveSingleResult(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        var saveVo = searchResult.SaveVoMap.Values.First();
        var preCheck = IsSkipStorage(saveVo, settingBean);

        if (preCheck != null)
        {
            throw new MusicLyricException(preCheck);
        }

        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);
        var session = CreateAudioSession(settingBean);

        try
        {
            var stem = await WriteToFile(folder, saveVo, settingBean, searchResult.EditedTextForSave);
            if (session != null)
            {
                await DownloadExtraResourcesIfEnabled(saveVo, settingBean, folder, stem, session);
                await RunAudioSessionAsync(session, settingBean);
            }
        }
        finally
        {
            if (session != null) TryDeleteDirectory(session.WorkDir);
        }

        return string.Format(ErrorMsgConst.SAVE_COMPLETE, 1, 0);
    }

    /// <summary>How many songs a batch prepares at once; the work is network bound, not CPU bound.</summary>
    private const int BatchConcurrency = 4;

    private async Task<string> SaveBatchResult(SearchResultViewModel searchResult, SettingBean settingBean,
        IWindowProvider windowProvider)
    {
        var folder = await ResolveSaveFolderAsync(settingBean, windowProvider);

        var items = searchResult.SaveVoMap.Values.ToList();
        var skipByIndex = new string?[items.Count];
        var savedByIndex = new bool[items.Count];

        // One audio session for the whole batch: the audio is downloaded to temporary files during the loop
        // and converted by a single converter run at the end, which is far faster than converting song by
        // song while the downloads are still going on.
        var session = CreateAudioSession(settingBean);

        // Lyrics, audio and cover of one song are independent of the next song, so prepare several at a time.
        // The gate serialises only the file-name/creation step, keeping conflict suffixes correct.
        var fileGate = new SemaphoreSlim(1, 1);

        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, items.Count),
                new ParallelOptions { MaxDegreeOfParallelism = BatchConcurrency },
                async (index, _) =>
                {
                    var saveVo = items[index];

                    try
                    {
                        var preCheck = IsSkipStorage(saveVo, settingBean);
                        if (preCheck != null)
                        {
                            skipByIndex[index] = preCheck;
                            return;
                        }

                        var stem = await WriteToFile(folder, saveVo, settingBean, null, fileGate);
                        if (session != null)
                        {
                            await DownloadExtraResourcesIfEnabled(saveVo, settingBean, folder, stem, session,
                                fileGate);
                        }

                        savedByIndex[index] = true;
                    }
                    catch (Exception ex)
                    {
                        // One bad song must not abort the rest of the batch.
                        _logger.Warn(ex, "Save song failed, songId={SongId}", saveVo.SongVo.DisplayId);
                        skipByIndex[index] = ex.Message;
                    }
                });

            if (session != null)
            {
                await RunAudioSessionAsync(session, settingBean);
            }
        }
        finally
        {
            fileGate.Dispose();
            if (session != null) TryDeleteDirectory(session.WorkDir);
        }

        // Rebuild the report in the original song order, so the console output stays readable and stable.
        var skipRes = new Dictionary<string, string>();
        var successRes = new HashSet<string>();

        for (var i = 0; i < items.Count; i++)
        {
            var saveVo = items[i];
            var resKey = $"{saveVo.SongVo.DisplayId}[{saveVo.SongVo.Name}]";

            if (savedByIndex[i])
            {
                successRes.Add(resKey);
            }
            else if (skipByIndex[i] != null)
            {
                skipRes[resKey] = skipByIndex[i]!;
            }
        }

        searchResult.ResetConsoleOutput(RenderUtils.RenderStorageResult(skipRes, successRes));

        return string.Format(ErrorMsgConst.SAVE_COMPLETE, successRes.Count, skipRes.Count);
    }

    /// <summary>The audio work of one save run: temporary downloads plus the jobs to convert at the end.</summary>
    private sealed class AudioSession
    {
        public string WorkDir { get; }

        public List<AudioConvertService.AudioJob> Jobs { get; } = [];

        private int _nextId;
        private readonly object _jobLock = new();

        public AudioSession(string workDir)
        {
            WorkDir = workDir;
        }

        public int NextId() => Interlocked.Increment(ref _nextId);

        public void AddJob(AudioConvertService.AudioJob job)
        {
            lock (_jobLock) Jobs.Add(job);
        }

        public AudioConvertService.AudioJob[] SnapshotJobs()
        {
            lock (_jobLock) return Jobs.ToArray();
        }
    }

    /// <summary>Null when neither conversion nor metadata writing nor the extra download is switched on.</summary>
    private static AudioSession? CreateAudioSession(SettingBean settingBean)
    {
        var config = settingBean.Config;
        if (!config.DownloadCoverAndSongLinkOnSave && !config.AudioConvertEnabled && !config.AudioWriteMetadata)
        {
            return null;
        }

        return new AudioSession(CreateWorkDirectory());
    }

    private static AudioConvertService CreateAudioService(SettingBean settingBean) =>
        new(() => settingBean.Config.AudioConverterPath);

    private static string CreateWorkDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "MusicLyricApp", "audio",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // A leftover temp folder is harmless and the OS cleans it up eventually.
        }
    }

    private static string TargetAudioFormat(SettingBean settingBean) =>
        settingBean.Config.AudioConvertFormat == AudioConvertFormatEnum.FLAC ? "flac" : "mp3";

    private static string TargetAudioExtension(SettingBean settingBean, string sourceExtension) =>
        settingBean.Config.AudioConvertEnabled ? TargetAudioFormat(settingBean) : sourceExtension;

    private static int ConvertQuality(SettingBean settingBean) =>
        settingBean.Config.AudioConvertFormat == AudioConvertFormatEnum.FLAC
            ? settingBean.Config.AudioConvertFlacLevel
            : settingBean.Config.AudioConvertMp3Bitrate;

    /// <summary>Downloads the cover into the work folder so the converter can embed it.</summary>
    private async Task<string> DownloadCoverToFileAsync(SaveVo saveVo, string workDir)
    {
        try
        {
            var ext = GetImageExt(saveVo.SongVo.Pics);
            using var client = CreateHttpClient(30);
            var bytes = await client.GetByteArrayAsync(saveVo.SongVo.Pics);
            var path = Path.Combine(workDir, $"cover-{Guid.NewGuid():N}.{ext}");
            await File.WriteAllBytesAsync(path, bytes);
            return path;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Download cover for metadata failed, songId={SongId}", saveVo.SongVo.DisplayId);
            return "";
        }
    }

    /// <summary>Converts every audio job of the run, in one converter process.</summary>
    private async Task RunAudioSessionAsync(AudioSession session, SettingBean settingBean)
    {
        if (session.Jobs.Count == 0) return;

        var jobs = session.SnapshotJobs();
        var results = await CreateAudioService(settingBean).ConvertAsync(jobs);
        for (var i = 0; i < results.Count && i < jobs.Length; i++)
        {
            if (!results[i].Success)
            {
                _logger.Warn("Audio conversion kept the original file: {Error}", results[i].Error);
            }
        }
    }

    private async Task DownloadExtraResourcesIfEnabled(SaveVo saveVo, SettingBean settingBean,
        IStorageFolder folder, string baseName, AudioSession session, SemaphoreSlim? fileGate = null)
    {
        if (_searchService == null)
        {
            return;
        }

        var config = settingBean.Config;
        var extras = config.DownloadCoverAndSongLinkOnSave;
        var metadata = config.AudioWriteMetadata;
        var convert = config.AudioConvertEnabled;

        if (!extras && !convert && !metadata)
        {
            return;
        }

        // The cover and the audio come from different hosts: start the small cover request first and await it
        // only once the audio is on disk, so its latency hides behind the much longer audio download.
        var coverTask = DownloadCoverBytesAsync(saveVo);
        var coverSaved = false;

        try
        {
            var musicApi = _searchService.GetMusicApi(saveVo.LyricVo.SearchSource);
            var linkResult = await Task.Run(() => musicApi.GetSongLink(saveVo.SongVo.DisplayId));
            if (!linkResult.IsSuccess() || string.IsNullOrWhiteSpace(linkResult.Data))
            {
                await SaveCoverFilesAsync(folder, baseName, settingBean, session, coverTask, fileGate);
                coverSaved = true;
                return;
            }

            using var client = CreateHttpClient(120);
            using var resp = await client.GetAsync(linkResult.Data);
            resp.EnsureSuccessStatusCode();
            var ext = ResolveAudioExt(linkResult.Data, resp.Content.Headers.ContentType?.MediaType);

            if (!convert && !metadata)
            {
                // Nothing to do beyond saving the file: keep the old direct path.
                var file = await CreateOutputFileAsync(folder, $"{baseName}.{ext}", settingBean, fileGate);
                await using (var output = await file.OpenWriteAsync())
                await using (var input = await resp.Content.ReadAsStreamAsync())
                {
                    await input.CopyToAsync(output);
                    await output.FlushAsync();
                }

                await SaveCoverFilesAsync(folder, baseName, settingBean, session, coverTask, fileGate);
                coverSaved = true;
                return;
            }

            var tempPath = Path.Combine(session.WorkDir, $"{session.NextId()}.{ext}");
            await using (var output = File.Create(tempPath))
            await using (var input = await resp.Content.ReadAsStreamAsync())
            {
                await input.CopyToAsync(output);
            }

            var coverForTag = await SaveCoverFilesAsync(folder, baseName, settingBean, session, coverTask, fileGate);
            coverSaved = true;

            var targetExt = TargetAudioExtension(settingBean, ext);
            var targetPath = ResolveOutputPath(folder, $"{baseName}.{targetExt}", settingBean, session.WorkDir);
            var fallbackPath = ResolveOutputPath(folder, $"{baseName}.{ext}", settingBean, session.WorkDir);

            session.AddJob(new AudioConvertService.AudioJob
            {
                SourcePath = tempPath,
                OutputPath = targetPath,
                Format = convert ? TargetAudioFormat(settingBean) : "none",
                Quality = ConvertQuality(settingBean),
                DurationMs = (int)saveVo.SongVo.Duration,
                Title = saveVo.SongVo.Name,
                Artist = string.Join(config.SingerSeparator, saveVo.SongVo.Singer),
                Album = saveVo.SongVo.Album,
                Date = saveVo.SongVo.PublishDate,
                CoverPath = coverForTag,
                FallbackPath = fallbackPath
            });
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Download song link on save failed, songId={SongId}", saveVo.SongVo.DisplayId);
        }
        finally
        {
            // The cover is independent of the audio: still write it when the song link failed.
            if (!coverSaved)
            {
                try
                {
                    await SaveCoverFilesAsync(folder, baseName, settingBean, session, coverTask, fileGate);
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Save cover on save failed, songId={SongId}", saveVo.SongVo.DisplayId);
                }
            }
        }
    }

    /// <summary>Downloads the cover once, in the background of the audio download; null on any failure.</summary>
    private async Task<(byte[] Bytes, string Ext)?> DownloadCoverBytesAsync(SaveVo saveVo)
    {
        if (string.IsNullOrWhiteSpace(saveVo.SongVo.Pics))
        {
            return null;
        }

        try
        {
            var ext = GetImageExt(saveVo.SongVo.Pics);
            using var client = CreateHttpClient(30);
            return (await client.GetByteArrayAsync(saveVo.SongVo.Pics), ext);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Download cover on save failed, songId={SongId}", saveVo.SongVo.DisplayId);
            return null;
        }
    }

    /// <returns>The cover file to embed when metadata is written, otherwise an empty string.</returns>
    private static async Task<string> SaveCoverFilesAsync(IStorageFolder folder, string baseName,
        SettingBean settingBean, AudioSession session, Task<(byte[] Bytes, string Ext)?> coverTask,
        SemaphoreSlim? fileGate)
    {
        var cover = await coverTask;
        if (cover == null)
        {
            return "";
        }

        var bytes = cover.Value.Bytes;
        var ext = cover.Value.Ext;

        if (settingBean.Config.DownloadCoverAndSongLinkOnSave)
        {
            var file = await CreateOutputFileAsync(folder, $"{baseName}-cover.{ext}", settingBean, fileGate);
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }

        if (!settingBean.Config.AudioWriteMetadata)
        {
            return "";
        }

        var coverPath = Path.Combine(session.WorkDir, $"cover-{session.NextId()}.{ext}");
        await File.WriteAllBytesAsync(coverPath, bytes);
        return coverPath;
    }

    private static string ResolveOutputPath(IStorageFolder folder, string desiredFileName,
        SettingBean settingBean, string fallbackDirectory)
    {
        var resolvedName = ResolveFileNameWithConflict(folder, desiredFileName, settingBean);
        var folderPath = folder.Path?.LocalPath;
        return string.IsNullOrWhiteSpace(folderPath)
            ? Path.Combine(fallbackDirectory, resolvedName)
            : Path.Combine(folderPath, resolvedName);
    }

    internal static string? IsSkipStorage(SaveVo saveVo, SettingBean settingBean)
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

        return null;
    }

    public async Task<IStorageFolder?> SelectFolderAndRememberAsync(SettingBean settingBean, IWindowProvider windowProvider)
    {
        var folder = await windowProvider.PickFolderAsync("Dialog.Folder.Output");
        if (folder != null)
        {
            RememberFolder(settingBean, folder);
        }
        return folder;
    }

    private async Task<IStorageFolder> ResolveSaveFolderAsync(SettingBean settingBean, IWindowProvider windowProvider)
    {
        var cached = await TryGetRememberedFolderAsync(settingBean, windowProvider);
        if (cached != null)
        {
            return cached;
        }

        var picked = await windowProvider.PickFolderAsync("Dialog.Folder.Output")
            ?? throw new MusicLyricException(ErrorMsgConst.STORAGE_FOLDER_ERROR);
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

    private void RememberFolder(SettingBean settingBean, IStorageFolder folder)
    {
        var path = folder.LocalPath();
        if (path == null)
        {
            return;
        }

        settingBean.Config.LastSaveFolderPath = path;
        SaveConfig(settingBean);
    }

    /// <summary>
    /// The file name, without extension, that a song's lyrics, audio and cover share: the 保存文件名 format from the
    /// settings, e.g. "晴天 - 周杰伦" for "晴天 - 周杰伦.lrc", ".mp3" and "-cover.jpg".
    /// </summary>
    internal static string OutputStem(SaveVo saveVo, SettingBean settingBean) =>
        GlobalUtils.GetOutputName(saveVo, settingBean.Config.OutputFileNameFormat,
            settingBean.Config.SingerSeparator, settingBean.Config.SingerCountLimit);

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

    /// <param name="editedContent">The lyrics as edited on the online lyrics page, written as they are instead of
    /// being generated again; null to generate them.</param>
    /// <summary>Writes the lyrics and returns the file name stem they actually got, so that the audio and the
    /// cover share it (including any conflict suffix like " (1)").</summary>
    private static async Task<string> WriteToFile(IStorageFolder folder, SaveVo saveVo, SettingBean settingBean,
        string? editedContent = null, SemaphoreSlim? fileGate = null)
    {
        var extension = settingBean.Param.OutputFileFormat.ToDescription().ToLower();
        var encoding = GlobalUtils.GetEncoding(settingBean.Param.Encoding);
        var filename = OutputStem(saveVo, settingBean);

        var res = editedContent != null
            ? [editedContent]
            : await LyricUtils.GetOutputContent(saveVo.LyricVo, settingBean);

        var isSingle = res.Count == 1;
        var resolvedStem = filename;

        for (var i = 0; i < res.Count; i++)
        {
            var fullName = isSingle ? $"{filename}.{extension}" : $"{filename}-{i}.{extension}";

            // Concurrent saves pick their conflict suffix in here: resolving and creating must not interleave,
            // otherwise two songs with the same name both believe " (1)" is still free.
            var resolvedName = fullName;
            IStorageFile file;
            if (fileGate != null) await fileGate.WaitAsync();
            try
            {
                resolvedName = ResolveFileNameWithConflict(folder, fullName, settingBean);
                file = await folder.CreateFileAsync(resolvedName)
                       ?? throw new IOException($"Unable to create output file: {resolvedName}");
            }
            finally
            {
                if (fileGate != null) fileGate.Release();
            }

            if (i == 0)
            {
                resolvedStem = Path.GetFileNameWithoutExtension(resolvedName);
            }

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, encoding);

            await writer.WriteAsync(res[i]);
            await writer.FlushAsync();
        }

        // Several lyric files are numbered "-0", "-1"; the audio still uses the plain stem.
        if (!isSingle && resolvedStem.EndsWith("-0", StringComparison.Ordinal))
        {
            resolvedStem = resolvedStem[..^2];
        }

        return resolvedStem;
    }

    private static async Task<IStorageFile> CreateOutputFileAsync(IStorageFolder folder, string desiredFileName,
        SettingBean settingBean, SemaphoreSlim? fileGate = null)
    {
        if (fileGate == null)
        {
            var resolved = ResolveFileNameWithConflict(folder, desiredFileName, settingBean);
            return await folder.CreateFileAsync(resolved)
                   ?? throw new IOException($"Unable to create output file: {resolved}");
        }

        await fileGate.WaitAsync();
        try
        {
            var resolved = ResolveFileNameWithConflict(folder, desiredFileName, settingBean);
            return await folder.CreateFileAsync(resolved)
                   ?? throw new IOException($"Unable to create output file: {resolved}");
        }
        finally
        {
            fileGate.Release();
        }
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


