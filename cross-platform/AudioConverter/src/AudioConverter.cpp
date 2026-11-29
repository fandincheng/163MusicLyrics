// AudioConverter — standalone, dependency-free audio transcoder + tagger used by MusicLyricApp.
//
// It replaces the former ffmpeg.exe command line: input is decoded with miniaudio (MP3 / FLAC / WAV,
// the formats the music APIs hand out), encoded with LAME (MP3) or libFLAC (FLAC), and the tags
// (title / artist / album / release date / track / duration / cover art) are written by this program
// itself — ID3v2.3 for MP3, Vorbis comments + PICTURE for FLAC.
//
// Jobs are described in a manifest file so that a whole batch is converted by ONE process: the jobs are
// spread over every CPU core, which is the main reason this is faster than spawning ffmpeg per song.
//
// Manifest format (UTF-8, one directive per line, every value base64 encoded so that paths and tags may
// contain spaces, '=', quotes, newlines or non-ASCII characters):
//
//   JOB
//   input   <base64 path>
//   output  <base64 path>
//   format  <base64: mp3 | flac | none>      (none = keep the audio, only tag it)
//   quality <plain int>                      (MP3: bitrate in kbps, FLAC: compression level 0-8)
//   title   <base64>
//   artist  <base64>
//   album   <base64>
//   date    <base64>
//   track   <base64>
//   comment <base64>
//   duration<plain int, milliseconds>
//   cover   <base64 path to a JPEG/PNG, may be empty>
//   END
//
// Output on stdout, one line per job:
//   R <index> OK <base64 output path>
//   R <index> ERR <base64 message>
// and a final line:
//   SUMMARY <ok> <failed>
//
// Exit code 0 when every job succeeded, 1 otherwise.

#ifdef _WIN32
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <io.h>
#endif

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#define MINIAUDIO_IMPLEMENTATION
#define MA_NO_DEVICE_IO
#define MA_NO_ENCODING
#define MA_NO_GENERATION
#define MA_NO_NODE_GRAPH
#define MA_NO_ENGINE
#define MA_NO_RESOURCE_MANAGER
#include "miniaudio.h"

#include "lame.h"

#include "FLAC/metadata.h"
#include "FLAC/stream_encoder.h"

// ------------------------------------------------------------------------------------------------
// Small helpers
// ------------------------------------------------------------------------------------------------

static std::string Trim(std::string s)
{
    while (!s.empty() && (s.back() == '\r' || s.back() == '\n' || s.back() == ' ' || s.back() == '\t'))
        s.pop_back();
    size_t i = 0;
    while (i < s.size() && (s[i] == ' ' || s[i] == '\t'))
        i++;
    return s.substr(i);
}

static std::string B64Decode(const std::string& in)
{
    static const char* table = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    int8_t map[256];
    memset(map, -1, sizeof(map));
    for (int i = 0; i < 64; i++) map[(unsigned char)table[i]] = (int8_t)i;

    std::string out;
    out.reserve(in.size() * 3 / 4 + 3);
    int val = 0, bits = -8;
    for (unsigned char c : in)
    {
        if (c == '=' || c == '\n' || c == '\r' || c == ' ') continue;
        int8_t d = map[c];
        if (d < 0) continue;
        val = (val << 6) + d;
        bits += 6;
        if (bits >= 0)
        {
            out.push_back((char)((val >> bits) & 0xFF));
            bits -= 8;
        }
    }
    return out;
}

static const char* B64Chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

static std::string B64Encode(const std::string& in)
{
    std::string out;
    out.reserve((in.size() + 2) / 3 * 4);
    size_t i = 0;
    while (i + 3 <= in.size())
    {
        uint32_t v = ((uint8_t)in[i] << 16) | ((uint8_t)in[i + 1] << 8) | (uint8_t)in[i + 2];
        out.push_back(B64Chars[(v >> 18) & 63]);
        out.push_back(B64Chars[(v >> 12) & 63]);
        out.push_back(B64Chars[(v >> 6) & 63]);
        out.push_back(B64Chars[v & 63]);
        i += 3;
    }
    if (i + 1 == in.size())
    {
        uint32_t v = ((uint8_t)in[i] << 16);
        out.push_back(B64Chars[(v >> 18) & 63]);
        out.push_back(B64Chars[(v >> 12) & 63]);
        out += "==";
    }
    else if (i + 2 == in.size())
    {
        uint32_t v = ((uint8_t)in[i] << 16) | ((uint8_t)in[i + 1] << 8);
        out.push_back(B64Chars[(v >> 18) & 63]);
        out.push_back(B64Chars[(v >> 12) & 63]);
        out.push_back(B64Chars[(v >> 6) & 63]);
        out.push_back('=');
    }
    return out;
}

// UTF-8 -> UTF-16LE bytes (with BOM), used by the ID3 writer so that Chinese tags are shown everywhere.
static std::string Utf8ToUtf16Le(const std::string& s, bool withBom)
{
    std::string out;
    if (withBom)
    {
        out.push_back((char)0xFF);
        out.push_back((char)0xFE);
    }
    size_t i = 0;
    while (i < s.size())
    {
        unsigned char c = (unsigned char)s[i];
        uint32_t cp;
        int extra;
        if (c < 0x80) { cp = c; extra = 0; }
        else if ((c & 0xE0) == 0xC0) { cp = c & 0x1F; extra = 1; }
        else if ((c & 0xF0) == 0xE0) { cp = c & 0x0F; extra = 2; }
        else if ((c & 0xF8) == 0xF0) { cp = c & 0x07; extra = 3; }
        else { cp = 0xFFFD; extra = 0; }

        for (int k = 0; k < extra; k++)
        {
            if (i + k + 1 >= s.size()) { cp = 0xFFFD; extra = 0; break; }
            cp = (cp << 6) | ((unsigned char)s[i + k + 1] & 0x3F);
        }
        i += extra + 1;

        if (cp < 0x10000)
        {
            out.push_back((char)(cp & 0xFF));
            out.push_back((char)((cp >> 8) & 0xFF));
        }
        else
        {
            cp -= 0x10000;
            uint16_t hi = (uint16_t)(0xD800 + (cp >> 10));
            uint16_t lo = (uint16_t)(0xDC00 + (cp & 0x3FF));
            out.push_back((char)(hi & 0xFF)); out.push_back((char)(hi >> 8));
            out.push_back((char)(lo & 0xFF)); out.push_back((char)(lo >> 8));
        }
    }
    return out;
}

#ifdef _WIN32
static std::wstring Utf8ToWide(const std::string& s)
{
    if (s.empty()) return std::wstring();
    int len = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), nullptr, 0);
    std::wstring w(len, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), &w[0], len);
    return w;
}
#endif

// fopen that understands UTF-8 paths. On Windows the wide-character API is used, so Chinese song and
// folder names work.
static FILE* OpenUtf8(const std::string& path, const char* mode)
{
#ifdef _WIN32
    std::wstring wpath = Utf8ToWide(path);
    std::wstring wmode;
    for (const char* p = mode; *p; p++) wmode.push_back((wchar_t)*p);
    return _wfopen(wpath.c_str(), wmode.c_str());
#else
    return fopen(path.c_str(), mode);
#endif
}

// Deleting / renaming must also go through the wide-character API on Windows, otherwise files whose
// name is Chinese cannot be touched.
static void RemoveFile(const std::string& path)
{
#ifdef _WIN32
    DeleteFileW(Utf8ToWide(path).c_str());
#else
    remove(path.c_str());
#endif
}

static bool RenameFile(const std::string& from, const std::string& to)
{
#ifdef _WIN32
    return MoveFileExW(Utf8ToWide(from).c_str(), Utf8ToWide(to).c_str(),
                       MOVEFILE_REPLACE_EXISTING | MOVEFILE_COPY_ALLOWED) != 0;
#else
    return rename(from.c_str(), to.c_str()) == 0;
#endif
}

static bool FileExists(const std::string& path)
{
    FILE* f = OpenUtf8(path, "rb");
    if (!f) return false;
    fclose(f);
    return true;
}

static std::string ReadFileAll(const std::string& path, bool& ok)
{
    ok = false;
    FILE* f = OpenUtf8(path, "rb");
    if (!f) return std::string();
    fseek(f, 0, SEEK_END);
    long long size = ftell(f);
    fseek(f, 0, SEEK_SET);
    if (size <= 0) { fclose(f); ok = true; return std::string(); }
    std::string data;
    data.resize((size_t)size);
    ok = fread(&data[0], 1, (size_t)size, f) == (size_t)size;
    fclose(f);
    return data;
}

static std::string DirNameOf(const std::string& path)
{
    size_t pos = path.find_last_of("/\\");
    return pos == std::string::npos ? std::string() : path.substr(0, pos);
}

static bool EnsureDir(const std::string& dir)
{
    if (dir.empty()) return true;
#ifdef _WIN32
    std::wstring w = Utf8ToWide(dir);
    DWORD attr = GetFileAttributesW(w.c_str());
    if (attr != INVALID_FILE_ATTRIBUTES) return true;
    return CreateDirectoryW(w.c_str(), nullptr) != 0 || GetLastError() == ERROR_ALREADY_EXISTS;
#else
    std::string cmd = "mkdir -p '" + dir + "'";
    return system(cmd.c_str()) == 0;
#endif
}

// ------------------------------------------------------------------------------------------------
// Job description
// ------------------------------------------------------------------------------------------------

struct Job
{
    std::string input;
    std::string output;
    std::string format = "none"; // mp3 | flac | none
    int quality = -1;            // MP3 kbps, FLAC level
    int durationMs = 0;
    std::string title;
    std::string artist;
    std::string album;
    std::string date;
    std::string track;
    std::string comment;
    std::string cover;
};

static void SetJobField(Job& job, const std::string& key, const std::string& rawValue)
{
    if (key == "quality")
    {
        job.quality = rawValue.empty() ? -1 : atoi(rawValue.c_str());
        return;
    }
    if (key == "duration")
    {
        job.durationMs = rawValue.empty() ? 0 : atoi(rawValue.c_str());
        return;
    }

    std::string value = B64Decode(rawValue);
    if (key == "input") job.input = value;
    else if (key == "output") job.output = value;
    else if (key == "format") job.format = value;
    else if (key == "title") job.title = value;
    else if (key == "artist") job.artist = value;
    else if (key == "album") job.album = value;
    else if (key == "date") job.date = value;
    else if (key == "track") job.track = value;
    else if (key == "comment") job.comment = value;
    else if (key == "cover") job.cover = value;
}

static bool ParseManifest(const char* path, std::vector<Job>& jobs, std::string& err)
{
    FILE* f = OpenUtf8(path, "rb");
    if (!f)
    {
        err = "cannot open manifest";
        return false;
    }

    std::string line;
    Job current;
    bool inJob = false;
    char buf[8192];
    std::string pending;

    auto handleLine = [&](std::string l) -> bool {
        l = Trim(l);
        if (l.empty() || l[0] == '#') return true;
        if (l == "JOB") { current = Job(); inJob = true; return true; }
        if (l == "END")
        {
            if (inJob && !current.input.empty() && !current.output.empty()) jobs.push_back(current);
            inJob = false;
            return true;
        }
        size_t sp = l.find(' ');
        if (sp == std::string::npos) return true;
        if (!inJob) return true;
        SetJobField(current, l.substr(0, sp), Trim(l.substr(sp + 1)));
        return true;
    };

    while (fgets(buf, sizeof(buf), f))
    {
        pending += buf;
        size_t nl;
        while ((nl = pending.find('\n')) != std::string::npos)
        {
            std::string one = pending.substr(0, nl);
            pending.erase(0, nl + 1);
            if (!handleLine(one)) break;
        }
    }
    if (!pending.empty()) handleLine(pending);
    fclose(f);

    if (jobs.empty())
    {
        err = "manifest has no jobs";
        return false;
    }
    return true;
}

// ------------------------------------------------------------------------------------------------
// ID3v2.3 (MP3 tags)
// ------------------------------------------------------------------------------------------------

static const char* CoverMime(const std::string& path, const std::string& data)
{
    std::string lower = path;
    std::transform(lower.begin(), lower.end(), lower.begin(), ::tolower);
    if (lower.size() > 4 && lower.substr(lower.size() - 4) == ".png") return "image/png";
    if (lower.size() > 5 && lower.substr(lower.size() - 5) == ".webp") return "image/webp";
    if (data.size() > 8 && (uint8_t)data[0] == 0x89 && data[1] == 'P') return "image/png";
    return "image/jpeg";
}

// ID3v2.4 sizes are "sync safe": seven bits per byte, so that a size can never look like a frame sync.
static void AppendSyncSafe32(std::string& out, uint32_t v)
{
    out.push_back((char)((v >> 21) & 0x7F));
    out.push_back((char)((v >> 14) & 0x7F));
    out.push_back((char)((v >> 7) & 0x7F));
    out.push_back((char)(v & 0x7F));
}

static void AppendBe32(std::string& out, uint32_t v)
{
    out.push_back((char)((v >> 24) & 0xFF));
    out.push_back((char)((v >> 16) & 0xFF));
    out.push_back((char)((v >> 8) & 0xFF));
    out.push_back((char)(v & 0xFF));
}

static void AppendTextFrame(std::string& out, const char* id, const std::string& textUtf8)
{
    if (textUtf8.empty()) return;
    std::string payload;
    payload.push_back(3); // UTF-8
    payload += textUtf8;

    out.append(id, 4);
    AppendSyncSafe32(out, (uint32_t)payload.size());
    out.push_back(0);
    out.push_back(0);
    out += payload;
}

static void AppendApicFrame(std::string& out, const std::string& mime, const std::string& image)
{
    if (image.empty()) return;
    std::string payload;
    payload.push_back(3); // UTF-8 description
    payload += mime;      // mime type is always ISO-8859-1
    payload.push_back(0);
    payload.push_back(0); // empty description
    payload.push_back(3); // front cover
    payload += image;

    out.append("APIC", 4);
    AppendSyncSafe32(out, (uint32_t)payload.size());
    out.push_back(0);
    out.push_back(0);
    out += payload;
}

static void AppendCommentFrame(std::string& out, const std::string& text)
{
    if (text.empty()) return;
    std::string payload;
    payload.push_back(3);          // UTF-8
    payload += "eng";              // 3-byte ISO-8859-1 language code
    payload.push_back(0);          // empty description
    payload += text;

    out.append("COMM", 4);
    AppendSyncSafe32(out, (uint32_t)payload.size());
    out.push_back(0);
    out.push_back(0);
    out += payload;
}

static std::string BuildId3Tag(const Job& job, const std::string& coverData, const std::string& coverPath)
{
    std::string frames;
    AppendTextFrame(frames, "TIT2", job.title);
    AppendTextFrame(frames, "TPE1", job.artist);
    AppendTextFrame(frames, "TALB", job.album);
    if (!job.date.empty()) AppendTextFrame(frames, "TDRC", job.date);
    if (!job.track.empty()) AppendTextFrame(frames, "TRCK", job.track);
    if (job.durationMs > 0) AppendTextFrame(frames, "TLEN", std::to_string(job.durationMs));
    AppendCommentFrame(frames, job.comment);
    if (!coverData.empty()) AppendApicFrame(frames, CoverMime(coverPath, coverData), coverData);

    std::string tag;
    tag.append("ID3", 3);
    tag.push_back(4); // version 2.4
    tag.push_back(0); // revision
    tag.push_back(0); // no flags
    AppendSyncSafe32(tag, (uint32_t)frames.size());
    tag += frames;
    return tag;
}

// Size of an existing ID3v2 tag at the head of the file, 0 when there is none. Both the plain (v2.2/2.3)
// and the sync-safe (v2.4) size encodings are handled.
static long long ExistingId3v2Size(FILE* f)
{
    unsigned char h[10];
    fseek(f, 0, SEEK_SET);
    if (fread(h, 1, 10, f) != 10) return 0;
    if (!(h[0] == 'I' && h[1] == 'D' && h[2] == '3')) return 0;

    long long size;
    if (h[3] == 4)
    {
        size = ((long long)(h[6] & 0x7F) << 21) | ((long long)(h[7] & 0x7F) << 14) |
               ((long long)(h[8] & 0x7F) << 7) | (h[9] & 0x7F);
    }
    else
    {
        size = ((long long)h[6] << 24) | ((long long)h[7] << 16) | ((long long)h[8] << 8) | h[9];
    }
    size += 10;
    if (h[5] & 0x10) size += 10; // footer
    return size;
}

// Writes <tag><audio bytes of source, old ID3 removed> to output.
static bool WriteTaggedCopy(const std::string& source, const std::string& output, const std::string& tag, std::string& err)
{
    FILE* in = OpenUtf8(source, "rb");
    if (!in) { err = "cannot open source audio"; return false; }

    FILE* out = OpenUtf8(output, "wb");
    if (!out) { fclose(in); err = "cannot create output file"; return false; }

    long long skip = ExistingId3v2Size(in);
    fseek(in, (long)skip, SEEK_SET);

    bool ok = true;
    if (!tag.empty() && fwrite(tag.data(), 1, tag.size(), out) != tag.size()) ok = false;

    char buf[65536];
    size_t n;
    while (ok && (n = fread(buf, 1, sizeof(buf), in)) > 0)
    {
        if (fwrite(buf, 1, n, out) != n) ok = false;
    }

    fclose(in);
    if (fflush(out) != 0) ok = false;
    fclose(out);

    if (!ok)
    {
        RemoveFile(output);
        err = "write failed (disk full?)";
    }
    return ok;
}

// ------------------------------------------------------------------------------------------------
// Cover art dimensions (needed by the FLAC PICTURE block)
// ------------------------------------------------------------------------------------------------

static void ImageSize(const std::string& data, int& width, int& height)
{
    width = 0;
    height = 0;
    if (data.size() < 24) return;

    if ((uint8_t)data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')
    {
        const unsigned char* p = (const unsigned char*)data.data();
        width = (p[16] << 24) | (p[17] << 16) | (p[18] << 8) | p[19];
        height = (p[20] << 24) | (p[21] << 16) | (p[22] << 8) | p[23];
        return;
    }

    const unsigned char* p = (const unsigned char*)data.data();
    if (p[0] != 0xFF || p[1] != 0xD8) return;

    size_t i = 2;
    while (i + 9 < data.size())
    {
        if (p[i] != 0xFF) { i++; continue; }
        unsigned char marker = p[i + 1];
        if (marker == 0xD8 || marker == 0xD9 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
        int len = (p[i + 2] << 8) | p[i + 3];
        if (len < 2) return;
        if ((marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7) ||
            (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF))
        {
            height = (p[i + 5] << 8) | p[i + 6];
            width = (p[i + 7] << 8) | p[i + 8];
            return;
        }
        i += 2 + len;
    }
}

// ------------------------------------------------------------------------------------------------
// Decoding helpers
// ------------------------------------------------------------------------------------------------

static ma_result InitDecoder(const std::string& path, const ma_decoder_config* cfg, ma_decoder* dec)
{
#ifdef _WIN32
    std::wstring w = Utf8ToWide(path);
    return ma_decoder_init_file_w(w.c_str(), cfg, dec);
#else
    return ma_decoder_init_file(path.c_str(), cfg, dec);
#endif
}

static bool RateSupportedByLame(int rate)
{
    switch (rate)
    {
    case 8000: case 11025: case 12000: case 16000: case 22050:
    case 24000: case 32000: case 44100: case 48000:
        return true;
    default:
        return false;
    }
}

// ------------------------------------------------------------------------------------------------
// MP3 encoding
// ------------------------------------------------------------------------------------------------

static bool EncodeMp3(const Job& job, const std::string& tmpPath,
                     const std::string& coverData, std::string& err)
{
    ma_decoder dec;
    ma_decoder_config cfg = ma_decoder_config_init(ma_format_s16, 0, 0);
    if (InitDecoder(job.input, &cfg, &dec) != MA_SUCCESS)
    {
        err = "unsupported or corrupted audio";
        return false;
    }

    int channels = (int)dec.outputChannels;
    int rate = (int)dec.outputSampleRate;
    bool reinit = false;
    if (channels > 2) { channels = 2; reinit = true; }
    if (channels < 1) channels = 2;
    if (!RateSupportedByLame(rate)) { rate = 44100; reinit = true; }

    if (reinit)
    {
        ma_decoder_uninit(&dec);
        cfg = ma_decoder_config_init(ma_format_s16, (ma_uint32)channels, (ma_uint32)rate);
        if (InitDecoder(job.input, &cfg, &dec) != MA_SUCCESS)
        {
            err = "unsupported or corrupted audio";
            return false;
        }
        channels = (int)dec.outputChannels;
        rate = (int)dec.outputSampleRate;
    }

    int bitrate = job.quality;
    if (bitrate <= 0) bitrate = 320;
    if (bitrate < 32) bitrate = 32;
    if (bitrate > 320) bitrate = 320;

    lame_t gfp = lame_init();
    if (!gfp)
    {
        ma_decoder_uninit(&dec);
        err = "cannot create MP3 encoder";
        return false;
    }

    lame_set_in_samplerate(gfp, rate);
    lame_set_num_channels(gfp, channels);
    lame_set_mode(gfp, channels == 1 ? MONO : JOINT_STEREO);
    lame_set_brate(gfp, bitrate);
    lame_set_VBR(gfp, vbr_off);
    lame_set_quality(gfp, 2);
    lame_set_bWriteVbrTag(gfp, 1);

    if (lame_init_params(gfp) < 0)
    {
        lame_close(gfp);
        ma_decoder_uninit(&dec);
        err = "cannot initialise MP3 encoder";
        return false;
    }

    FILE* out = OpenUtf8(tmpPath, "wb");
    if (!out)
    {
        lame_close(gfp);
        ma_decoder_uninit(&dec);
        err = "cannot create output file";
        return false;
    }

    const int framesPerRead = 4096;
    std::vector<int16_t> pcm((size_t)framesPerRead * channels);
    std::vector<unsigned char> mp3buf(65536);

    bool ok = true;
    while (true)
    {
        ma_uint64 got = 0;
        ma_result r = ma_decoder_read_pcm_frames(&dec, pcm.data(), framesPerRead, &got);
        if (r != MA_SUCCESS && r != MA_AT_END) { ok = false; err = "decode failed"; break; }
        if (got == 0) break;

        int n = lame_encode_buffer_interleaved(gfp, (short*)pcm.data(), (int)got, mp3buf.data(), (int)mp3buf.size());
        if (n < 0) { ok = false; err = "MP3 encoding failed"; break; }
        if (n > 0 && fwrite(mp3buf.data(), 1, (size_t)n, out) != (size_t)n) { ok = false; err = "write failed"; break; }
    }

    if (ok)
    {
        int n = lame_encode_flush(gfp, mp3buf.data(), (int)mp3buf.size());
        if (n > 0 && fwrite(mp3buf.data(), 1, (size_t)n, out) != (size_t)n) { ok = false; err = "write failed"; }
    }

    if (fflush(out) != 0 && ok) { ok = false; err = "write failed"; }
    fclose(out);
    lame_close(gfp);
    ma_decoder_uninit(&dec);

    if (!ok)
    {
        RemoveFile(tmpPath);
        return false;
    }
    return true;
}

// ------------------------------------------------------------------------------------------------
// FLAC encoding
// ------------------------------------------------------------------------------------------------

static bool AddVorbisComment(FLAC__StreamMetadata* block, const char* name, const std::string& value)
{
    if (value.empty()) return true;
    FLAC__StreamMetadata_VorbisComment_Entry entry;
    if (!FLAC__metadata_object_vorbiscomment_entry_from_name_value_pair(&entry, name, value.c_str()))
        return false;
    bool added = FLAC__metadata_object_vorbiscomment_append_comment(block, entry, /*copy=*/true);
    free(entry.entry);
    return added;
}

static bool EncodeFlac(const Job& job, const std::string& tmpPath,
                       const std::string& coverData, const std::string& coverPath, std::string& err)
{
    ma_decoder dec;
    ma_decoder_config cfg = ma_decoder_config_init(ma_format_s32, 0, 0);
    if (InitDecoder(job.input, &cfg, &dec) != MA_SUCCESS)
    {
        err = "unsupported or corrupted audio";
        return false;
    }

    int channels = (int)dec.outputChannels;
    int rate = (int)dec.outputSampleRate;
    if (channels < 1) channels = 2;

    ma_uint64 totalFrames = 0;
    ma_decoder_get_length_in_pcm_frames(&dec, &totalFrames);

    // Read a first block and look at the lowest bits to keep the source bit depth (16 bit stays 16 bit,
    // 24 bit stays 24 bit) instead of always writing 16.
    const ma_uint64 preFrames = 16384;
    std::vector<int32_t> pre((size_t)preFrames * channels);
    ma_uint64 preGot = 0;
    ma_decoder_read_pcm_frames(&dec, pre.data(), preFrames, &preGot);

    uint32_t orMask = 0;
    for (ma_uint64 i = 0; i < preGot * (ma_uint64)channels; i++) orMask |= (uint32_t)pre[i];
    int bits = ((orMask & 0xFF) != 0) ? 24 : 16;

    FLAC__StreamEncoder* enc = FLAC__stream_encoder_new();
    if (!enc)
    {
        ma_decoder_uninit(&dec);
        err = "cannot create FLAC encoder";
        return false;
    }

    int level = job.quality;
    if (level < 0) level = 5;
    if (level > 8) level = 8;

    FLAC__stream_encoder_set_channels(enc, (unsigned)channels);
    FLAC__stream_encoder_set_bits_per_sample(enc, (unsigned)bits);
    FLAC__stream_encoder_set_sample_rate(enc, (unsigned)rate);
    FLAC__stream_encoder_set_compression_level(enc, (unsigned)level);
    FLAC__stream_encoder_set_verify(enc, false);
    if (totalFrames > 0) FLAC__stream_encoder_set_total_samples_estimate(enc, totalFrames);

    // Tags travel in the frame header, so a single encoding pass writes both audio and metadata.
    FLAC__StreamMetadata* comments = FLAC__metadata_object_new(FLAC__METADATA_TYPE_VORBIS_COMMENT);
    FLAC__StreamMetadata* picture = nullptr;
    bool metaOk = comments != nullptr;
    if (metaOk) metaOk = AddVorbisComment(comments, "TITLE", job.title) &&
                         AddVorbisComment(comments, "ARTIST", job.artist) &&
                         AddVorbisComment(comments, "ALBUM", job.album) &&
                         AddVorbisComment(comments, "DATE", job.date) &&
                         AddVorbisComment(comments, "TRACKNUMBER", job.track) &&
                         AddVorbisComment(comments, "COMMENT", job.comment);

    if (!coverData.empty())
    {
        picture = FLAC__metadata_object_new(FLAC__METADATA_TYPE_PICTURE);
        if (!picture) metaOk = false;
        else
        {
            int w = 0, h = 0;
            ImageSize(coverData, w, h);
            const char* mime = CoverMime(coverPath, coverData);
            FLAC__metadata_object_picture_set_mime_type(picture, (char*)mime, true);
            FLAC__metadata_object_picture_set_description(picture, (FLAC__byte*)"", true);
            picture->data.picture.type = FLAC__STREAM_METADATA_PICTURE_TYPE_FRONT_COVER;
            picture->data.picture.width = (FLAC__uint32)w;
            picture->data.picture.height = (FLAC__uint32)h;
            picture->data.picture.depth = 24;
            picture->data.picture.colors = 0;
            if (!FLAC__metadata_object_picture_set_data(picture, (FLAC__byte*)coverData.data(),
                                                        (FLAC__uint32)coverData.size(), true))
                metaOk = false;
        }
    }

    FLAC__StreamMetadata* blocks[2];
    int blockCount = 0;
    if (comments) blocks[blockCount++] = comments;
    if (picture) blocks[blockCount++] = picture;
    if (metaOk) metaOk = FLAC__stream_encoder_set_metadata(enc, blocks, (unsigned)blockCount);

    if (!metaOk)
    {
        if (comments) FLAC__metadata_object_delete(comments);
        if (picture) FLAC__metadata_object_delete(picture);
        FLAC__stream_encoder_delete(enc);
        ma_decoder_uninit(&dec);
        err = "cannot build FLAC metadata";
        return false;
    }

    FILE* out = OpenUtf8(tmpPath, "wb+");
    if (!out)
    {
        FLAC__metadata_object_delete(comments);
        if (picture) FLAC__metadata_object_delete(picture);
        FLAC__stream_encoder_delete(enc);
        ma_decoder_uninit(&dec);
        err = "cannot create output file";
        return false;
    }

    bool ok = true;
    bool encoderOwnsFile = false;
    if (FLAC__stream_encoder_init_FILE(enc, out, nullptr, nullptr) != FLAC__STREAM_ENCODER_INIT_STATUS_OK)
    {
        ok = false;
        err = "cannot initialise FLAC encoder";
    }
    else
    {
        // init_FILE hands the FILE* to the encoder: it closes the file itself in finish(). Closing it
        // here as well would be a double fclose.
        encoderOwnsFile = true;
    }

    std::vector<FLAC__int32> samples;
    auto convertAndFeed = [&](const int32_t* src, ma_uint64 frames) -> bool {
        samples.resize((size_t)frames * channels);
        size_t n = samples.size();
        if (bits == 16) for (size_t i = 0; i < n; i++) samples[i] = src[i] >> 16;
        else for (size_t i = 0; i < n; i++) samples[i] = src[i] >> 8;
        return FLAC__stream_encoder_process_interleaved(enc, samples.data(), (unsigned)frames) != 0;
    };

    if (ok && preGot > 0) ok = convertAndFeed(pre.data(), preGot);

    const int framesPerRead = 8192;
    std::vector<int32_t> pcm((size_t)framesPerRead * channels);
    while (ok)
    {
        ma_uint64 got = 0;
        ma_result r = ma_decoder_read_pcm_frames(&dec, pcm.data(), framesPerRead, &got);
        if (r != MA_SUCCESS && r != MA_AT_END) { ok = false; err = "decode failed"; break; }
        if (got == 0) break;
        if (!convertAndFeed(pcm.data(), got)) { ok = false; err = "FLAC encoding failed"; break; }
    }

    if (ok && FLAC__stream_encoder_finish(enc) == false) { ok = false; err = "FLAC encoding failed"; }

    if (!encoderOwnsFile) fclose(out);
    FLAC__stream_encoder_delete(enc);
    FLAC__metadata_object_delete(comments);
    if (picture) FLAC__metadata_object_delete(picture);
    ma_decoder_uninit(&dec);

    if (!ok) RemoveFile(tmpPath);
    return ok;
}

// ------------------------------------------------------------------------------------------------
// Tagging only (conversion switched off)
// ------------------------------------------------------------------------------------------------

// ------------------------------------------------------------------------------------------------
// One job
// ------------------------------------------------------------------------------------------------

static bool RunJob(const Job& job, std::string& err)
{
    std::string outDir = DirNameOf(job.output);
    EnsureDir(outDir);

    std::string coverData;
    if (!job.cover.empty())
    {
        bool ok = false;
        coverData = ReadFileAll(job.cover, ok);
        if (!ok) coverData.clear();
    }

    std::string format = job.format;
    std::transform(format.begin(), format.end(), format.begin(), ::tolower);

    std::string target = job.output;
    std::string tmp = job.output + ".part";

    if (format == "mp3")
    {
        if (!EncodeMp3(job, tmp, coverData, err)) return false;
        std::string tag = BuildId3Tag(job, coverData, job.cover);
        bool ok = WriteTaggedCopy(tmp, target, tag, err);
        RemoveFile(tmp);
        return ok;
    }

    if (format == "flac")
    {
        if (!EncodeFlac(job, tmp, coverData, job.cover, err)) return false;
        RemoveFile(target);
        if (!RenameFile(tmp, target))
        {
            // rename across volumes fails; fall back to a copy.
            bool ok = false;
            std::string data = ReadFileAll(tmp, ok);
            if (!ok) { err = "cannot move output file"; RemoveFile(tmp); return false; }
            FILE* f = OpenUtf8(target, "wb");
            if (!f) { err = "cannot move output file"; RemoveFile(tmp); return false; }
            fwrite(data.data(), 1, data.size(), f);
            fclose(f);
            RemoveFile(tmp);
        }
        return true;
    }

    if (format == "none")
    {
        std::string lower = job.input;
        std::transform(lower.begin(), lower.end(), lower.begin(), ::tolower);
        if (lower.size() > 4 && lower.substr(lower.size() - 4) == ".mp3")
        {
            std::string tag = BuildId3Tag(job, coverData, job.cover);
            return WriteTaggedCopy(job.input, job.output, tag, err);
        }
        // FLAC (or anything else that miniaudio reads): lossless re-encode with new tags.
        Job copy = job;
        copy.format = "flac";
        copy.quality = 5;
        if (!EncodeFlac(copy, tmp, coverData, job.cover, err)) return false;
        RemoveFile(target);
        if (!RenameFile(tmp, target)) { err = "cannot move output file"; RemoveFile(tmp); return false; }
        return true;
    }

    err = "unknown format: " + job.format;
    return false;
}

// ------------------------------------------------------------------------------------------------
// main
// ------------------------------------------------------------------------------------------------

int main(int argc, char** argv)
{
#ifdef _WIN32
    SetConsoleOutputCP(CP_UTF8);
#endif

    std::string manifest;
    int threads = 0;

    for (int i = 1; i < argc; i++)
    {
        if (strcmp(argv[i], "--manifest") == 0 && i + 1 < argc) manifest = argv[++i];
        else if (strcmp(argv[i], "--threads") == 0 && i + 1 < argc) threads = atoi(argv[++i]);
    }

    if (manifest.empty())
    {
        fprintf(stderr, "usage: AudioConverter --manifest <file> [--threads N]\n");
        return 2;
    }

    std::vector<Job> jobs;
    std::string err;
    if (!ParseManifest(manifest.c_str(), jobs, err))
    {
        printf("SUMMARY 0 %d\n", 1);
        fprintf(stderr, "manifest error: %s\n", err.c_str());
        return 1;
    }

    if (threads <= 0)
    {
        threads = (int)std::thread::hardware_concurrency();
        if (threads <= 0) threads = 4;
    }
    if (threads > 8) threads = 8; // eight LAME/FLAC instances already saturate a normal machine
    if (threads > (int)jobs.size()) threads = (int)jobs.size();

    std::atomic<size_t> next{0};
    std::atomic<int> okCount{0};
    std::atomic<int> failCount{0};
    std::mutex printLock;

    auto worker = [&]() {
        while (true)
        {
            size_t index = next.fetch_add(1);
            if (index >= jobs.size()) break;

            std::string jobErr;
            bool ok = false;
            try
            {
                ok = RunJob(jobs[index], jobErr);
            }
            catch (const std::exception& e)
            {
                ok = false;
                jobErr = e.what();
            }
            catch (...)
            {
                ok = false;
                jobErr = "unknown error";
            }

            std::string line;
            if (ok)
            {
                okCount.fetch_add(1);
                line = "R " + std::to_string(index) + " OK " + B64Encode(jobs[index].output);
            }
            else
            {
                failCount.fetch_add(1);
                if (jobErr.empty()) jobErr = "conversion failed";
                line = "R " + std::to_string(index) + " ERR " + B64Encode(jobErr);
            }

            std::lock_guard<std::mutex> guard(printLock);
            printf("%s\n", line.c_str());
            fflush(stdout);
        }
    };

    std::vector<std::thread> pool;
    for (int i = 0; i < threads; i++) pool.emplace_back(worker);
    for (auto& t : pool) t.join();

    printf("SUMMARY %d %d\n", okCount.load(), failCount.load());
    fflush(stdout);
    return failCount.load() == 0 ? 0 : 1;
}
