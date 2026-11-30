# Twitch Stream Recorder

[![Release](https://img.shields.io/github/v/release/ni-k1ta/twitch-stream-recorder)](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest)
![Windows | Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-informational)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Automatically records a Twitch channel whenever it goes live, transcodes the recording and (optionally) publishes it to a Telegram channel. Comes as a desktop app with a tray icon and as a headless console service for servers.

## Features

- **Live detection** — Twitch EventSub (WebSocket) `stream.online` / `stream.offline` / `channel.update`; also picks up a stream that is already live on start.
- **Recording** — [Streamlink](https://streamlink.github.io/) captures the preferred quality and pipes it into FFmpeg; Streamlink crashes are survived without losing the recorded part.
- **Hardware-aware transcoding** — the best encoder for the machine is detected automatically by test-encoding with every candidate: NVIDIA NVENC → AMD (AMF on Windows, VAAPI on Linux) → Intel Quick Sync → CPU (x264). Falls back to the CPU if the GPU encoder fails mid-stream.
- **Telegram publishing** (optional) — a "stream is live" post with title and category (kept up to date), the full-quality VOD in the channel and a 720p copy as a reply in the discussion group, with thumbnails. Files over Telegram's 2 GB limit are split automatically.
- **Desktop app** — live status, transcoding/upload progress, log viewer, recording history, settings UI, Twitch sign-in with a device code, tray icon, run at login.
- **Headless mode** — the same recorder as a console program, e.g. as a systemd service.
- **Housekeeping** — retention-based cleanup of raw captures, recordings and logs; a disk space guard during recordings.
- **Dependency management** — installs FFmpeg and Streamlink when missing (winget/Chocolatey on Windows, apt on Linux) and keeps them updated.
- Automatic OAuth token refresh.

## Requirements

- Windows 10/11 or Linux (x64)
- [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) — the desktop app needs the .NET Desktop Runtime on Windows
- FFmpeg and Streamlink (installed automatically if missing)
- A [Twitch application](https://dev.twitch.tv/console/apps) — its Client ID (a "Public" client is enough for the built-in sign-in)
- For Telegram publishing: a bot that is an admin of the channel and its discussion group, and API credentials from [my.telegram.org](https://my.telegram.org/apps)

## Installation

Download the archive for your platform from the [latest release](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest) and extract it.

| Archive | Contents |
| --- | --- |
| `TwitchStreamRecorder-*-win-x64.zip` | Desktop app (`TwitchStreamRecorder.exe`) and console service (`twitch-stream-recorder.exe`) |
| `TwitchStreamRecorder-*-linux-x64.tar.gz` | Desktop app (`TwitchStreamRecorder`) and console service (`twitch-stream-recorder`) |

### Desktop app

Run `TwitchStreamRecorder`. On first start the settings window opens: enter the channel and the Twitch Client ID, click **Sign in with Twitch** and confirm the code in the browser. Telegram publishing can be enabled on the Telegram tab.

Settings are stored in `%APPDATA%\TwitchStreamRecorder` (Windows) or `~/.config/twitch-stream-recorder` (Linux); recordings go to `Videos/TwitchStreamRecorder` by default. A `recorder.json` from the console version placed next to the executable is imported on first start.

### Console service

Copy [`recorder.example.json`](recorder.example.json) to `recorder.json` next to the executable, fill it in and run:

```sh
./twitch-stream-recorder                      # uses ./recorder.json
./twitch-stream-recorder --config /etc/twitch-recorder/recorder.json
```

Logs, recordings and Telegram session data are stored next to the config file. Stop with `Ctrl+C` / `SIGTERM` — pending work is finished, child processes are terminated and EventSub subscriptions removed.

Example systemd unit:

```ini
[Service]
ExecStart=/opt/twitch-stream-recorder/twitch-stream-recorder --config /opt/twitch-stream-recorder/recorder.json
Restart=on-failure
User=recorder

[Install]
WantedBy=multi-user.target
```

## Configuration

Both modes use the same settings (the desktop app edits them in its UI). See [`recorder.example.json`](recorder.example.json) for all fields.

| Setting | Description |
| --- | --- |
| `ClientId`, `ClientSecret` | Twitch application; the secret is only needed for confidential clients |
| `UserToken`, `RefreshToken` | Twitch user tokens (filled by the sign-in; refreshed automatically) |
| `ChannelLogin` | Channel to record |
| `TelegramEnabled` | Publish to Telegram; without it recordings are only saved to disk |
| `TelegramBotToken`, `TelegramApiId`, `TelegramApiHash` | Bot token and MTProto API credentials (uploads up to 2 GB) |
| `TelegramChannelId`, `TelegramChannelChatId` | Channel and its discussion group (720p replies) |
| `TelegramLogChatId` | Chat for error notifications; `0` disables |
| `TelegramPreviewVideo` | Video for the "stream is live" post; empty = Twitch thumbnail |
| `SocialLinks` | Links appended to posts, in order; `Twitch` is also used for the headline link |
| `Upload720p` | Encode and post a 720p copy |
| `OutputDirectory` | Recordings folder |
| `StreamQuality` | Streamlink stream selector, e.g. `1080p,best,720p` |
| `VideoEncoder` | `auto` (detect) or `hevc_nvenc`, `hevc_amf`, `hevc_vaapi`, `hevc_qsv`, `libx264`, `libx265`, `copy` |
| `SegmentMinutes` | Length of one output file |
| `*RetentionDays/Hours`, `MinFreeSpaceGb` | Cleanup and disk guard |
| `FfmpegPath`, `StreamlinkPath`, `AutoInstallTools`, `AutoUpdateTools` | External tools |

> The settings file contains secrets — never commit it.

## Output

```
<output>/<login>_YYYY-MM-DD/
    buffer_HH_mm/buffer0.ts ...            raw capture (removed after BufferRetentionDays)
    result_HH_mm_FINISHED/rec000_*.mp4     transcoded VOD (removed after ResultRetentionDays)
```

Only folders matching this pattern are ever cleaned up, so the output folder can be shared with other files.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet build
dotnet test                                       # unit + integration tests (integration tests need ffmpeg)
dotnet run --project src/TwitchStreamRecorder.App # desktop app
dotnet run --project src/TwitchStreamRecorder.Cli # console service
```

| Project | |
| --- | --- |
| `src/TwitchStreamRecorder.Core` | Recorder: Twitch, Streamlink/FFmpeg pipeline, Telegram, cleanup |
| `src/TwitchStreamRecorder.App` | Desktop app ([Avalonia](https://avaloniaui.net/)) |
| `src/TwitchStreamRecorder.Cli` | Console service |
| `tests/TwitchStreamRecorder.Tests` | xUnit tests |

Built with [TwitchLib](https://github.com/TwitchLib/TwitchLib), [Telegram.Bot](https://github.com/TelegramBots/Telegram.Bot), [WTelegramBot](https://github.com/wiz0u/WTelegramBot), [FFMpegCore](https://github.com/rosenbjerg/FFMpegCore), [Serilog](https://serilog.net/) and [Avalonia](https://avaloniaui.net/).

## License

[MIT](LICENSE)
