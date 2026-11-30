# Twitch Stream Recorder

[![Release](https://img.shields.io/github/v/release/ni-k1ta/twitch-stream-recorder)](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A console service that automatically records a Twitch channel whenever it goes live, transcodes the recording and publishes it to a Telegram channel.

## Features

- **Live detection** — subscribes to Twitch EventSub (WebSocket) `stream.online` / `stream.offline` / `channel.update` events; also checks on startup whether the stream is already live.
- **Recording** — [Streamlink](https://streamlink.github.io/) captures the best available quality (1080p preferred) and pipes it into FFmpeg in segments.
- **Transcoding** — HEVC via Intel Quick Sync (`hevc_qsv`) for the original quality, plus an additional 720p H.264 version.
- **Telegram publishing** — posts a "stream started" message with title and category (updated on channel changes), then uploads the 1080p VOD to the channel and the 720p VOD to its discussion chat, with generated thumbnails. Files over ~1.9 GB are split automatically.
- **OAuth token refresh** — access tokens are refreshed in the background and persisted to the config file.
- **Housekeeping** — retention-based cleanup of buffers, results and logs, plus a disk space guard (keeps at least 5 GB free).
- **Dependency management** — installs FFmpeg and Streamlink via `winget` (or `choco`) if missing and checks for updates every 14 days.
- Structured logging (Serilog) to console and daily rolling files; errors can also be forwarded to a Telegram chat.

## Requirements

- Windows 10 or 11 (x64)
- [.NET 8 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- Intel CPU with Quick Sync Video (for `hevc_qsv` encoding)
- FFmpeg and Streamlink in `PATH` (installed automatically via `winget` / `choco` if absent)
- A [Twitch application](https://dev.twitch.tv/console/apps) (Client ID / Secret) and a user access + refresh token
- A Telegram bot added as an administrator to the target channel and its discussion group

## Installation

Download the archive from the [latest release](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest), extract it, create `recorder.json` next to the executable (see [Configuration](#configuration)) and run `TwitchStreamsRecorder.exe`.

## Configuration

Copy [`recorder.example.json`](recorder.example.json) to `recorder.json` next to the executable and fill in the values:

```json
{
  "ClientId": "<twitch client id>",
  "ClientSecret": "<twitch client secret>",
  "UserToken": "<twitch user access token>",
  "RefreshToken": "<twitch refresh token>",
  "ChannelLogin": "<twitch channel login>",
  "TelegramBotToken": "<telegram bot token>",
  "TelegramApiId": 0,
  "TelegramApiHash": "<telegram api hash>",
  "TelegramChannelId": "@your_channel",
  "TelegramChannelChatId": "<discussion group id>",
  "TelegramLogChatId": 0,
  "SocialLinks": {
    "Twitch": "https://www.twitch.tv/<login>",
    "TG": "https://t.me/<channel>"
  }
}
```

| Field | Description |
| --- | --- |
| `ClientId`, `ClientSecret` | Twitch application credentials (required) |
| `UserToken`, `RefreshToken` | Twitch user tokens; `UserToken` is refreshed and written back automatically |
| `ChannelLogin` | Login of the channel to record (required) |
| `TelegramBotToken` | Telegram bot token (required) |
| `TelegramApiId`, `TelegramApiHash` | Telegram API credentials from [my.telegram.org](https://my.telegram.org/apps), used to upload videos up to 2 GB (required) |
| `TelegramChannelId` | Telegram channel for VOD posts |
| `TelegramChannelChatId` | Discussion group linked to the channel (720p uploads) |
| `TelegramLogChatId` | Chat that receives error logs from the bot; `0` disables it |
| `SocialLinks` | Links appended to channel posts, in display order (optional). The `Twitch` entry is also used for the "stream is live" link; defaults to `twitch.tv/<ChannelLogin>` |

> `recorder.json` contains secrets — never commit it to version control.

## Output

All data is stored next to the executable:

| Path | Content | Retention |
| --- | --- | --- |
| `<login>_<date>/buffer_*` | Raw recording segments | 5 days |
| `<login>_<date>/result_*` | Transcoded 1080p VOD | 10 days |
| `<login>_<date>/.../720p` | 720p VOD | 10 hours after upload |
| `<login>_.log`, `*.log` | Logs (daily rotation) | 10 days |

Stop the service with `Ctrl+C` — it finishes pending work, terminates child processes and removes EventSub subscriptions.

## Building from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer.

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Built with [TwitchLib](https://github.com/TwitchLib/TwitchLib), [Telegram.Bot](https://github.com/TelegramBots/Telegram.Bot), [WTelegramBot](https://github.com/wiz0u/WTelegramBot), [FFMpegCore](https://github.com/rosenbjerg/FFMpegCore), [Serilog](https://serilog.net/) and [TagLibSharp](https://github.com/mono/taglib-sharp).

## License

[MIT](LICENSE)
