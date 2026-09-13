using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MusicLyricApp.Models;
using NLog;

namespace MusicLyricApp.Core.Service;

/// <summary>
/// 基于 ffmpeg 的音频转码与元数据写入服务。
/// 参考 Navigator-Audio-Toolkit 的思路：下载原始音频 → ffmpeg 转码为标准 FLAC/MP3 →
/// 在转码过程中通过 -metadata 写入歌名/歌手/专辑/发行时间，并嵌入封面。
/// </summary>
public static class AudioConvertService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>
    /// 定位 ffmpeg 可执行文件。优先级：配置路径 > 程序目录 > 系统 PATH。
    /// </summary>
    public static string? LocateFfmpeg(string configuredPath)
    {
        // 1. 用户配置的路径
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            return configuredPath;
        }

        // 2. 程序所在目录（ffmpeg.exe / ffmpeg）
        var appDir = AppContext.BaseDirectory;
        foreach (var name in new[] { "ffmpeg.exe", "ffmpeg" })
        {
            var p = Path.Combine(appDir, name);
            if (File.Exists(p))
            {
                return p;
            }
        }

        // 3. 系统 PATH
        try
        {
            var target = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
            var finder = OperatingSystem.IsWindows() ? "where" : "which";
            var psi = new ProcessStartInfo
            {
                FileName = finder,
                Arguments = target,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();

            var firstLine = output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim();

            if (!string.IsNullOrWhiteSpace(firstLine) && File.Exists(firstLine))
            {
                return firstLine;
            }
        }
        catch
        {
            // 忽略查找失败
        }

        return null;
    }

    /// <summary>
    /// 使用 ffmpeg 将输入音频转码为标准 FLAC/MP3，并写入元数据与封面。
    /// </summary>
    /// <param name="inputPath">原始音频文件路径（临时文件）</param>
    /// <param name="outputPath">转码后输出路径</param>
    /// <param name="songVo">歌曲元数据</param>
    /// <param name="coverPath">封面图片路径（可为空）</param>
    /// <param name="config">应用配置</param>
    /// <param name="singerSeparator">歌手分隔符</param>
    /// <returns>true 表示转码成功且输出文件存在；false 表示失败，调用方应回退保存原始文件</returns>
    public static bool ConvertAndTag(
        string inputPath,
        string outputPath,
        SongVo songVo,
        string? coverPath,
        ConfigBean config,
        string singerSeparator = ",")
    {
        var ffmpeg = LocateFfmpeg(config.FfmpegPath);
        if (ffmpeg == null)
        {
            Logger.Warn("ffmpeg not found, skip audio conversion and metadata writing");
            return false;
        }

        try
        {
            var args = new List<string> { "-y", "-i", inputPath };

            var hasCover = config.AudioWriteMetadata &&
                           !string.IsNullOrWhiteSpace(coverPath) &&
                           File.Exists(coverPath);

            if (hasCover)
            {
                args.Add("-i");
                args.Add(coverPath);
                args.Add("-map");
                args.Add("0:a");
                args.Add("-map");
                args.Add("1:v");
                args.Add("-c:v");
                args.Add("mjpeg");
                args.Add("-disposition:v:1");
                args.Add("attached_pic");
            }

            // 编码器与质量
            if (config.AudioConvertFormat == AudioConvertFormatEnum.FLAC)
            {
                args.Add("-c:a");
                args.Add("flac");
                args.Add("-compression_level");
                args.Add(string.IsNullOrWhiteSpace(config.AudioConvertQuality) ? "8" : config.AudioConvertQuality);
            }
            else
            {
                args.Add("-c:a");
                args.Add("libmp3lame");
                var br = string.IsNullOrWhiteSpace(config.AudioConvertQuality) ? "320" : config.AudioConvertQuality;
                args.Add("-b:a");
                args.Add($"{br}k");
            }

            // 元数据（歌名 / 歌手 / 专辑 / 发行时间）
            if (config.AudioWriteMetadata)
            {
                if (!string.IsNullOrWhiteSpace(songVo.Name))
                {
                    args.Add("-metadata");
                    args.Add($"title={songVo.Name}");
                }

                var artist = songVo.Singer != null && songVo.Singer.Length > 0
                    ? string.Join(singerSeparator, songVo.Singer)
                    : string.Empty;
                if (!string.IsNullOrWhiteSpace(artist))
                {
                    args.Add("-metadata");
                    args.Add($"artist={artist}");
                }

                if (!string.IsNullOrWhiteSpace(songVo.Album))
                {
                    args.Add("-metadata");
                    args.Add($"album={songVo.Album}");
                }

                if (!string.IsNullOrWhiteSpace(songVo.PublishDate))
                {
                    args.Add("-metadata");
                    args.Add($"date={songVo.PublishDate}");
                }

                if (hasCover)
                {
                    args.Add("-metadata:s:v");
                    args.Add("title=Album cover");
                    args.Add("-metadata:s:v");
                    args.Add("comment=Cover (front)");
                }
            }

            args.Add(outputPath);

            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                Logger.Warn("ffmpeg process failed to start");
                return false;
            }

            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();

            if (proc.ExitCode != 0)
            {
                Logger.Warn("ffmpeg exit code {Code}, stderr: {Stderr}", proc.ExitCode,
                    stderr.Length > 2000 ? stderr[..2000] : stderr);
                return false;
            }

            return File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "AudioConvertService.ConvertAndTag failed, input={Input}", inputPath);
            return false;
        }
    }
}
