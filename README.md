<div align="center">

<img src="docs/logo.webp" width="460" alt="For Honor: Unchained">

**The downloader. It sets up For Honor: Unchained with a few clicks.**

[<img src="docs/button-download.svg" height="40" alt="Download">](../../releases/latest) [<img src="docs/button-patreon.svg" height="40" alt="Support me on Patreon">](https://www.patreon.com/c/junaidirf) [<img src="docs/button-gumroad.svg" height="40" alt="Support me on Gumroad">](https://junaidirf.gumroad.com/l/kpstkb)

[For Honor: Unchained](https://github.com/JunaidIRF/FHUnchained) &nbsp;|&nbsp; [**Setup guide**](https://junaidirf.github.io/unchained-docs/) &nbsp;|&nbsp; [Website](https://junaidirf.github.io/#unchained)

<img src="docs/modes.webp" width="840" alt="Choosing how to set it up: keep my game as it is, or patch this folder directly">

</div>

## Get it

Step by step with pictures: **[setup guide](https://junaidirf.github.io/unchained-docs/)**

1. Download `FHUCDownloader_standalone.zip` from the [latest release](../../releases/latest).
2. Extract the whole zip and start `FHUCDownloader.exe`.
3. Choose **I have For Honor installed**, or **Download For Honor** (116 GB).
4. If you have it installed, choose one:
   - **Keep my game as it is**: makes a separate folder. About 5 GB more, on the same drive.
   - **Patch this folder directly**: changes the game in that folder. Use a copy.
5. When it's done, press **Play**.

**By downloading or using this mod, you certify that you own a legally purchased copy of the original game.**

**Updates:** when there is a new version, a line at the bottom of the window says so. Nothing is downloaded before you click it. Your settings and saves stay.

Your Steam password is never saved, only a login token if you want.

<table>
<tr>
<td width="50%"><img src="docs/start.webp" width="100%" alt="The first screen"><br><b>Finds your game</b><br>Steam or Ubisoft Connect, any version. Or it downloads the game.</td>
<td width="50%"><img src="docs/download.webp" width="100%" alt="A download running"><br><b>Pause and resume</b><br>Close it at any time, it goes on where it was. Verify and repair are built in.</td>
</tr>
</table>

## Building
Needs the .NET 10 SDK:

    build_release.bat

`python tests/update.py FHUCDownloader/bin/Debug/net10.0-windows/FHUCDownloader.exe` checks the update with made-up releases (needs Python and a Debug build: `dotnet build FHUCDownloader`).

## Licence
GPL-2.0, see [LICENSE](LICENSE). Copyright (C) 2026 [JunaidIRF](https://junaidirf.github.io).

`DepotDownloaderMod-master` is a changed copy of [DepotDownloader](https://github.com/SteamRE/DepotDownloader) by the SteamRE team, GPL-2.0; our changes in it are marked with `FHU`. Icons by [Lucide](https://lucide.dev).

A fan project, not affiliated with or endorsed by Ubisoft or Valve. For Honor is a trademark of Ubisoft Entertainment.
