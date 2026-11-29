# AudioConverter

A small, dependency-free audio converter used by MusicLyricApp to turn downloaded songs into a standard
FLAC / MP3 file and to write the song metadata. It replaces the old bundled `ffmpeg.exe`.

## Why not ffmpeg

* One process handles the whole batch, so a 100-song save starts one converter instead of 100 processes.
* The binary is ~2.5 MB and only imports `KERNEL32`, `ADVAPI32` and the C runtime — no DLL beside it,
  nothing to unpack, nothing to fail on a locked-down machine.
* No re-encode round-trip through a pipe: audio is decoded and encoded in memory, tags are written directly.

## Engines

| Part | Library | Notes |
| --- | --- | --- |
| Decode | [miniaudio](https://miniaud.io/) | MP3, FLAC, WAV, OGG/Vorbis; single header, no external codec DLLs |
| MP3 encode | [LAME](https://lame.sourceforge.io/) 3.100 | CBR, 32–320 kbps |
| FLAC encode | [libFLAC](https://xiph.org/flac/) 1.4.3 | compression level 0–8 |
| Tags | own writer | ID3v2.4 (UTF-8) for MP3, Vorbis comments + PICTURE for FLAC |

`format none` keeps the original audio bitstream untouched and only writes/replaces the tags (MP3: a fresh
ID3v2.4 header in front of the original frames; FLAC: lossless re-encode of the decoded stream).

## Usage

```
AudioConverter --manifest <file> [--threads N]
```

The manifest is line based; every value except the two integers is base64 of UTF-8, which keeps paths with
spaces, quotes or Chinese characters safe on Windows:

```
JOB
input <b64>      # source audio
output <b64>     # final path
format <b64>     # mp3 | flac | none
quality <int>    # kbps for mp3, 0-8 for flac
duration <int>   # milliseconds
title <b64>
artist <b64>
album <b64>
date <b64>
track <b64>
comment <b64>
cover <b64>      # image path, may be empty
END
```

Progress is reported on stdout as `R <index> OK <b64 output>` or `R <index> ERR <b64 message>`, followed by
`SUMMARY <success> <failed>`. Jobs are independent: a failure never aborts the rest.

## Build (Windows, cross compiled from Linux)

```bash
x86_64-w64-mingw32-g++ -O2 -std=c++17 -static -static-libgcc -static-libstdc++ \
  -DFLAC__NO_DLL -I third_party -I third_party/flac -I third_party/lame \
  src/AudioConverter.cpp -o AudioConverter.exe \
  <lame>/libmp3lame.a <flac>/libFLAC.a -lssp -lwinpthread
```

LAME and libFLAC must be built with the same cross toolchain; libFLAC needs `-DFLAC__NO_DLL` or its symbols
are renamed to `__imp_*`.
