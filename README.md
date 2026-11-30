# Twitch Stream Recorder

[![Release](https://img.shields.io/github/v/release/ni-k1ta/twitch-stream-recorder)](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest)
![Windows | Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-informational)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Automatically records a Twitch channel whenever it goes live, transcodes the recording and (optionally) publishes it to a Telegram channel. Comes as a desktop app with a tray icon and as a headless console service for servers.

## Features

- **Live detection** — Twitch EventSub (WebSocket) `stream.online` / `stream.offline` / `channel.update`; also picks up a stream that is already live on start.
- **Recording** — [Streamlink](https://streamlink.github.io/) writes the stream to a buffer file at network speed; FFmpeg transcodes from that buffer as fast as the machine allows, so a slow PC falls behind but never loses footage. Streamlink crashes and network outages are survived (when Streamlink gives up but Twitch still reports the channel live, recording resumes). Optional limit of the recording length.
- **Hardware-aware transcoding** — the best encoder for the machine is detected automatically by test-encoding with every candidate: HEVC on the GPU (NVIDIA NVENC → AMD AMF on Windows / VAAPI on Linux → Intel Quick Sync), then H.264 on the GPU (older GPUs), then the CPU (x264). Falls back to the CPU if the GPU encoder fails mid-stream. Quality presets are editable per encoder, as fields or as a raw FFmpeg options string.
- **Crash-safe** — live transcoding writes Matroska, which stays readable if the process is killed; it is remuxed to MP4 afterwards. Stopping offers to finish processing what was recorded, and recordings interrupted by a crash or power loss can be processed on the next start.
- **Telegram publishing** (optional) — a "stream is live" post with title and category (kept up to date; its text is a Markdown template per stage), the full-quality VOD in the channel and a 720p copy as a reply in the discussion group, with thumbnails. Files over Telegram's 2 GB limit are split automatically.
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

Run `TwitchStreamRecorder` (the interface is in Russian). On first start the settings window opens: enter the channel and the Twitch Client ID, click **Войти через Twitch** (sign in with Twitch) and confirm the code in the browser. Telegram publishing can be enabled on the Telegram tab.

Stopping while a stream is being recorded or processed asks whether to finish processing what was recorded (saved to disk, not published) or to abort right away; the same applies to closing the app.

Settings are stored in `%APPDATA%\TwitchStreamRecorder` (Windows) or `~/.config/twitch-stream-recorder` (Linux); recordings go to `Videos/TwitchStreamRecorder` by default. A `recorder.json` from the console version placed next to the executable is imported on first start.

### Console service

Copy [`recorder.example.json`](recorder.example.json) to `recorder.json` next to the executable, fill it in and run:

```sh
./twitch-stream-recorder                      # uses ./recorder.json
./twitch-stream-recorder --config /etc/twitch-recorder/recorder.json
```

Logs, recordings and Telegram session data are stored next to the config file.

Stopping: `Ctrl+C` ends a running recording and finishes processing what was recorded (press it again to abort). `SIGTERM` (e.g. `systemctl stop`) aborts right away; with `RecoverUnfinishedSessions` the interrupted recording is processed on the next start. Either way child processes are terminated and EventSub subscriptions removed.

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
| `TelegramTemplates` | Markdown templates of the post: `Live`, `Ended`, `Uploaded`, `Final` (see below); empty = built-in text |
| `SocialLinks` | Links appended to posts, in order; `Twitch` is also used for the headline link |
| `Upload720p` | Encode and post a 720p copy |
| `OutputDirectory` | Recordings folder |
| `StreamQuality` | Streamlink stream selector, e.g. `1080p,best,720p` |
| `VideoEncoder` | `auto` (detect) or `hevc_nvenc`, `hevc_amf`, `hevc_vaapi`, `hevc_qsv`, `h264_nvenc`, `h264_amf`, `h264_vaapi`, `h264_qsv`, `libx264`, `libx265`, `copy` |
| `Encoder720p` | Encoder of the 720p copy: `auto` (H.264 on the detected GPU, else `libx264`) or one of the H.264 encoders |
| `EncoderArgs`, `EncoderArgs720p` | Custom quality presets per encoder — the FFmpeg options after `-c:v`, e.g. `{ "libx264": "-preset faster -crf 23" }` |
| `SegmentMinutes` | The recording is saved in files of this length (does not limit the recording) |
| `MaxRecordingMinutes` | Stop recording a stream after this many minutes; `0` = until the stream ends |
| `RecoverUnfinishedSessions` | On start, process recordings interrupted by a crash, power loss or an aborted stop (saved to disk only) |
| `*RetentionDays/Hours`, `MinFreeSpaceGb` | Cleanup and disk guard |
| `FfmpegPath`, `StreamlinkPath`, `AutoInstallTools`, `AutoUpdateTools` | External tools |

> The settings file contains secrets — never commit it.

### Post templates

The headline post is one message that is edited as the stream progresses; each stage has its own template. Templates use Telegram's [Rich Markdown](https://core.telegram.org/bots/api#formatting-options) syntax, limited to what Telegram allows in media captions:

```
**bold**  *italic*  <u>underline</u>  ~~strikethrough~~  ||spoiler||  `code`  [text](https://url)
> quote line      <blockquote expandable>collapsible quote</blockquote>      \* = literal character
```

Placeholders: `{titles}` / `{categories}` (all titles / categories of the stream, one per line), `{title}`, `{category}` (current), `{date}`, `{link}` (stream link), `{links}` (`SocialLinks` joined with ` ⬩ `), `{channel}`. Inserted values are escaped, so titles with `*` or `_` are shown as typed. Posts with a preview are captions and are limited to 1024 characters.

## Output

```
<output>/<login>_YYYY-MM-DD/
    buffer_HH_mm/buffer0.ts ...            raw capture (removed after BufferRetentionDays)
    result_HH_mm_FINISHED/rec000_*.mp4     transcoded VOD (removed after ResultRetentionDays)
    result_HH_mm/rec000_*.temp.mkv         while transcoding (playable even if interrupted)
```

Only folders matching this pattern are ever cleaned up, so the output folder can be shared with other files. Each buffer folder holds a small `.recorder-state` file that marks whether its recording was fully processed (used by `RecoverUnfinishedSessions`).

## Upgrading from 1.x

The console service reads the 1.x `recorder.json` as is; new settings get their defaults, and with the default templates the Telegram post looks exactly as before. Quality presets are unchanged; the only difference in the output is that files are transcoded into `.temp.mkv` and remuxed to `.mp4` (previously `.temp.mp4`), and on Windows the encoder is now detected automatically instead of always using Quick Sync — set `"VideoEncoder": "hevc_qsv"` to keep the old behaviour. Recordings made by 1.x are never picked up by the recovery.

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
