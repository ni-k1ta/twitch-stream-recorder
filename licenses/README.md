# Third-party components

Twitch Stream Recorder includes these components. Each is covered by its own license.

| Component | Used in | License |
|-----------|---------|---------|
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) (with its Fluent theme and platform packages) | desktop app | MIT License |
| [ANGLE](https://chromium.googlesource.com/angle/angle) (Avalonia.Angle.Windows.Natives) | desktop app, Windows | BSD 3-Clause License |
| [SkiaSharp](https://github.com/mono/SkiaSharp), [HarfBuzzSharp](https://github.com/mono/SkiaSharp) and the native Skia and HarfBuzz libraries | desktop app | MIT License (Skia: BSD 3-Clause License) |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus), [MicroCom](https://github.com/kekekeks/MicroCom) | desktop app | MIT License |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | desktop app | MIT License |
| [Inter](https://github.com/rsms/inter) font | desktop app | SIL Open Font License 1.1, see [Inter-OFL.txt](Inter-OFL.txt) |
| [Material Symbols](https://github.com/google/material-design-icons) icons | desktop app | Apache License 2.0 |
| [TwitchLib](https://github.com/TwitchLib/TwitchLib) (Api, EventSub) | desktop app, console service | MIT License |
| [Telegram.Bot](https://github.com/TelegramBots/Telegram.Bot) | desktop app, console service | MIT License |
| [WTelegramBot](https://github.com/wiz0u/WTelegramBot), [WTelegramClient](https://github.com/wiz0u/WTelegramClient) | desktop app, console service | MIT License |
| [FFMpegCore](https://github.com/rosenbjerg/FFMpegCore), [Instances](https://github.com/rosenbjerg/Instances) | desktop app, console service | MIT License |
| [TagLib#](https://github.com/mono/taglib-sharp) | desktop app, console service | GNU Lesser General Public License 2.1, see [LGPL-2.1.txt](LGPL-2.1.txt). It ships as a separate, unmodified `TagLibSharp.dll` that can be replaced. |
| [Serilog](https://github.com/serilog/serilog) and its Console and File sinks | desktop app, console service | Apache License 2.0 |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore), Microsoft.Extensions libraries | desktop app, console service | MIT License |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | desktop app, console service | Apache License 2.0 |
| [SQLite](https://www.sqlite.org/) | desktop app, console service | Public domain |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) | desktop app, console service | MIT License |

Not included, installed separately (by the app or by you) and run as separate programs:

| Program | License |
|---------|---------|
| [FFmpeg](https://ffmpeg.org/) | GNU LGPL 2.1 or GNU GPL, depending on the build |
| [Streamlink](https://streamlink.github.io/) | BSD 2-Clause License |
| [.NET runtime](https://dotnet.microsoft.com/) | MIT License |
