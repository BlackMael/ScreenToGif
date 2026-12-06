<p align="center">
  <img align="center" alt="MyScreenToGif logo" src="Assets/logo.png" width="144" />
</p>

<h1 align="center">MyScreenToGif 🎬</h1>

<p align="center">
  A personal fork of <a href="https://github.com/NickeManarin/ScreenToGif">ScreenToGif</a> by Nicke Manarin, maintained by Martin Harris.
</p>

<p align="center">Record a selected area of your <strong>screen</strong>, live feed from your <strong>webcam</strong> or live drawings from a <strong>sketchboard</strong>. Afterward, edit and save the animation as a gif, apng, webp, avif, video, psd or png image.</p>

<p align="center">
  ⚠️ Requires the <a href="https://dotnet.microsoft.com/en-us/download/dotnet/10.0">.NET 10 Desktop Runtime</a> (or above). ⚠️
</p>

## About this fork

> **This fork is purely for my own personal use.** It isn't distributed, supported or intended as a replacement for ScreenToGif. It's public only because it's a GitHub fork. Changes are made to suit my own needs and may never go back to the original project.

MyScreenToGif is based on ScreenToGif 2.43.2. All credit for the app goes to Nicke Manarin and the ScreenToGif contributors. Please don't report problems with this fork to the original project; open an issue [here](https://github.com/BlackMael/ScreenToGif/issues) instead.

If you just want ScreenToGif, use the [original project](https://github.com/NickeManarin/ScreenToGif) and its [releases](https://github.com/NickeManarin/ScreenToGif/releases).

### What's different from ScreenToGif

**Platform and dependencies**

* Targets .NET 10 LTS (upstream targets .NET 9). The SDK is pinned in `global.json`.
* DirectX (Desktop Duplication) capture uses [Vortice](https://github.com/amerkoleci/Vortice.Windows) instead of the unmaintained SharpDX.
* NuGet packages are updated, including SharpCompress 0.50.12 for security advisory GHSA-6c8g-7p36-r338.
* The app targets the Windows 10 SDK (`net10.0-windows10.0.26100.0`) so it can use Windows Runtime APIs. This adds about 25 MB of Windows SDK libraries to the app.

**New features**

* **Windows Graphics Capture:** with DirectX selected in **Options › Recorder › Capture mode**, tick **Use Windows Graphics Capture** to record with the newer capture API of Windows 10 version 2004 or newer, instead of Desktop Duplication. It also works on laptops with two graphics cards, where Desktop Duplication often fails. Windows 10 shows a yellow border around the captured screen; Windows 11 doesn't.
  * **Only capture when something changes** works with it too. Windows 11 version 24H2 or newer reports the changed areas of each frame; older versions compare the pixels of the capture region with the previous frame instead.
  * Saving to files and to the memory cache are both supported.

**Fixes**

* H.264 and HEVC NVENC exports no longer fail with "Using global_quality with nvenc is not supported".
* WebP and AVIF exports work with FFmpeg 6 and later. `-vsync` in custom FFmpeg arguments is converted to `-fps_mode` for those versions.
* APNG, WebP and AVIF exports no longer get an extra copy of the last frame.
* Canceling a video import no longer crashes the app.
* The Statistics panel no longer shows a misleading unit for the duration.

**Branding and hidden features**

* The app shows the MyScreenToGif name and logo in window titles, dialogs, the tray icon and the About page. The executable and the settings and temporary folders keep the "ScreenToGif" name, so existing settings keep working.
* The update check is off and its options are hidden, because it would install upstream releases over this fork.
* Feedback is off: the Feedback menu item, the Editor's feedback button and the Send buttons in error dialogs are hidden, because they email the original author.
* The Donate and Language pages are hidden from Options.
* Translation updates are downloaded from this fork's repository.

These switches live in [`ScreenToGif.Util/Fork.cs`](ScreenToGif.Util/Fork.cs), so changes from upstream can be merged with few conflicts.

## Download

This fork doesn't publish releases yet. Build it from source as described below.

## Building

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 10.0.404 or a later .NET 10 feature band (see `global.json`).

```
dotnet build GifRecorder.sln -c Release
```

The app is built to `ScreenToGif/bin/Release/net10.0-windows10.0.26100.0/ScreenToGif.exe`.

* **Visual Studio:** open `GifRecorder.sln` and run the `ScreenToGif` project. XAML views get a light background in the designer, so labels stay readable with dark themes.
* **VS Code:** press F5. `.vscode/launch.json` builds the project in Debug and starts it under the .NET debugger (requires the C# extension).
* **Publishing:** profiles for x86, x64 and ARM64 (framework-dependent, light and self-contained) are in `ScreenToGif/Properties/PublishProfiles`.

FFmpeg and Gifski are optional and are downloaded from **Options › Extras**.

## Keeping up with upstream

```
git remote add upstream https://github.com/NickeManarin/ScreenToGif.git
git fetch upstream
git merge upstream/master
```

## License

Licensed under the [Microsoft Public License (Ms-PL)](LICENSE.txt), the same license as ScreenToGif.
