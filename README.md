# Twitch Stream Recorder

[![Release](https://img.shields.io/github/v/release/ni-k1ta/twitch-stream-recorder)](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest)
![Windows | Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-informational)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
[![License: freeware](https://img.shields.io/badge/License-freeware-blue.svg)](LICENSE)

Records a Twitch channel automatically whenever it goes live, transcodes the recording on the GPU and, if you want, publishes it to a Telegram channel. Comes as a desktop app with a tray icon and as a console service for servers.

<p>
  <img src="screenshots/main_recording.png" width="410" alt="Main window: recording a stream, processing and log">
  <img src="screenshots/main_recordings.png" width="410" alt="Main window: list of recordings">
</p>
<p>
  <img src="screenshots/settings_recording.png" width="280" alt="Settings: encoder and quality preset">
  <img src="screenshots/settings_telegram.png" width="280" alt="Settings: Telegram post template with preview">
</p>

## How it works

```mermaid
flowchart LR
    TW["Twitch"] -- "stream goes live" --> R["Twitch Stream Recorder<br/>on your PC or server"]
    R -- "Streamlink + FFmpeg" --> D["Recordings<br/>on disk"]
    R -. "optional" .-> TG["Your Telegram channel"]
```

The app listens to Twitch for the moment the channel goes live, records the stream with [Streamlink](https://streamlink.github.io/) and transcodes it with [FFmpeg](https://ffmpeg.org/) while it is still running. When the stream ends, the recording is ready on disk and, if Telegram publishing is on, uploaded to your channel.

## Features

- **Automatic start**: recording begins as soon as the channel goes live, also when the stream is already running at startup. Network outages and Streamlink crashes do not end the recording while the channel is live.
- **Uses your graphics card**: the best encoder is picked by a quick test (HEVC on NVIDIA, AMD or Intel GPUs, then H.264, then the CPU). If the GPU fails mid-stream, the CPU takes over. Quality presets can be edited.
- **Nothing is lost**: the stream is saved at network speed first and transcoded as fast as the computer can, so a slow PC falls behind but keeps every minute. Recordings interrupted by a crash or power loss can be finished on the next start.
- **Telegram publishing** (optional): a "stream is live" post that is updated as the stream goes on (its text is your own template), the full-quality video in the channel and a 720p copy in the discussion group. Files over 2 GB are split.
- **Desktop app**: live status, progress, log, list of recordings, settings, Twitch sign-in with a code, tray icon, run at login. The interface is in Russian.
- **Console service** for servers, e.g. as a systemd unit.
- **Housekeeping**: old recordings and logs are deleted after the periods you set; a free space guard works during recording.
- FFmpeg and Streamlink are installed and updated automatically (winget or Chocolatey on Windows, apt on Linux).

## Installation

Requires Windows 10/11 or Linux (x64) and the [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (on Windows, the .NET Desktop Runtime for the desktop app).

Download the archive for your system from the [latest release](https://github.com/ni-k1ta/twitch-stream-recorder/releases/latest) and extract it:

| Archive | Contents |
| --- | --- |
| `TwitchStreamRecorder-*-win-x64.zip` | Desktop app `TwitchStreamRecorder.exe` and console service `twitch-stream-recorder.exe` |
| `TwitchStreamRecorder-*-linux-x64.tar.gz` | Desktop app `TwitchStreamRecorder` and console service `twitch-stream-recorder` |

You will also need a [Twitch application](https://dev.twitch.tv/console/apps) (its Client ID; the "Public" type is enough) and, for Telegram publishing, a bot that is an admin of your channel and its discussion group plus API credentials from [my.telegram.org](https://my.telegram.org/apps).

### Desktop app

Run `TwitchStreamRecorder`. On first start the settings open: enter the channel and the Client ID, click **Войти через Twitch** (sign in with Twitch) and confirm the code in the browser. Telegram publishing is turned on in the Telegram tab.

Settings are kept in `%APPDATA%\TwitchStreamRecorder` (Windows) or `~/.config/twitch-stream-recorder` (Linux); recordings go to `Videos/TwitchStreamRecorder` by default.

### Console service

Copy `recorder.example.json` from the archive to `recorder.json`, fill it in and run:

```sh
./twitch-stream-recorder                       # uses ./recorder.json
./twitch-stream-recorder --config /etc/twitch-recorder/recorder.json
./twitch-stream-recorder --version
```

`Ctrl+C` stops the recording and finishes processing what was recorded (press it again to stop right away). `SIGTERM`, e.g. `systemctl stop`, stops right away. Example systemd unit:

```ini
[Service]
ExecStart=/opt/twitch-stream-recorder/twitch-stream-recorder --config /opt/twitch-stream-recorder/recorder.json
Restart=on-failure
User=recorder

[Install]
WantedBy=multi-user.target
```

The settings file contains your tokens: keep it private.

### Upgrading from 1.x

The console service reads the 1.x `recorder.json` as is, and the desktop app imports it on first start if it lies next to the executable. On Windows the encoder is now chosen automatically; set `"VideoEncoder": "hevc_qsv"` to keep the 1.x behaviour.

## Privacy

Twitch Stream Recorder has no servers of its own and collects nothing. It talks only to Twitch and, if you turn it on, to Telegram, on your behalf; tokens, logs and recordings stay on your computer.

Full text: [privacy policy](https://ni-k1ta.github.io/twitch-stream-recorder/privacy/).

## Support

Twitch Stream Recorder is free. If it has been useful to you, you can support the author: [ni-k1ta.github.io/support](https://ni-k1ta.github.io/support/).

## License

Twitch Stream Recorder is free to download and use: [ni-k1ta Freeware License](LICENSE). Publishing the app anywhere else, or changed versions of it, needs written permission from the author.

Third-party components are listed in [licenses](licenses/README.md).
