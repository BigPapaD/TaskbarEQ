# TaskbarEQ

Media controls that live **inside the Windows taskbar**, with no popup window:

![TaskbarEQ in the Windows taskbar while a song plays](docs/taskbareq-high.gif)

> [!WARNING]
> **Photosensitive epilepsy:** the [fullscreen visualizer](#fullscreen-visualizer) can show flashing lights and fast patterns,
> which may trigger seizures in some people. Don't open it if you or anyone who can see the screen may be sensitive to them.
> It only opens when you ask for it; Esc or a click closes it.

* **Album art, title and artist** of whatever is playing (Spotify, YouTube in a browser, Apple Music, VLC, Media Player... anything that shows up in Windows' own media controls).
* **Play/pause** and **forward** buttons. Forward is "next track" by default; it can also skip ahead 10 or 30 seconds (Settings → Player).
* **Winamp-style spectrum analyzer**: green → yellow → red bars with falling peak caps, fed by whatever your speakers are playing (WASAPI loopback, no driver or setup needed), or by [another output or input](#voicemeeter-and-other-audio-software) you choose.
* **Seven visualizer modes**, see below. Click the visualizer to switch.
* **[Fullscreen visualizer](#fullscreen-visualizer)** on one display or all of them, playing Winamp's MilkDrop presets with [projectM](https://github.com/projectM-visualizer/projectm).
* Thin timeline under the title: click or drag to seek.
* **Long titles scroll** past, so you can read all of them.
* **Accent lighting**: a soft glow around the album art in the cover's own colours.
* **Beat pulse**: that glow brightens with the bass.
* **Color themes** for the visualizer: colours from the album art, six presets, or your own three colours.
* **Can hide when nothing is playing**: after a minute (adjustable) the player fades out, and it returns when music starts. Off by default; switch
  it on in the right-click menu or the settings.
* **[Several displays](#several-displays)**: show the player on as many taskbars as you like, and let it move to another display while an app is fullscreen.
* **Pauses in fullscreen**: while a game or video hides the taskbar, the player there stops drawing. It stops listening when it is hidden everywhere.
* Mouse wheel over the track name changes the volume of the app that plays the music; over the rest of the player, the system volume.

## Requirements

64-bit Windows 11, or Windows 10 version 2004 or later, with a horizontal taskbar.

## Get started

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). It is only needed for building.
2. In this folder, run:

   ```
   dotnet publish -p:PublishProfile=win-x64
   ```

3. Put `publish\TaskbarEQ.exe` where you want to keep it, and start it. It is a single file with everything included.

The player appears in the free space of your taskbar, left or right of your app icons. If the taskbar is too full to fit
the player, it hides; start `TaskbarEQ.exe` again to open its menu at the mouse pointer.

* **Start with Windows**: switch it on in the right-click menu. If you move the exe later, start it once from its new place
  and Windows will use that from then on.
* **Update**: right-click the player → Exit, then replace the exe. Your settings stay.
* **Remove**: switch off Start with Windows, right-click → Exit, and delete the exe. Settings and log are in the two folders
  named under [Controls](#controls).

## Visualizer modes

| Mode | Shows |
|------|-------|
| Bars | The classic spectrum analyzer, in four styles: Classic LED, Normal, Fire, Line |
| Wave | Winamp's oscilloscope: the shape of the sound as a line |
| Filled wave | The same wave filled from the centre, green to red |
| Mirrored bars | Bars growing up and down from the middle |
| Smooth curve | The spectrum as one flowing, filled line |
| Stereo level meter | Loudness of the left (top) and right (bottom) channel |
| Scrolling spectrogram | The last few seconds scrolling past, low notes at the bottom |

![The seven visualizer modes on a dark and a light taskbar](docs/visualizer-modes.png)

The color themes:

![The color themes, with the colours taken from different album covers](docs/color-themes.png)

## Controls

| Where | Action |
|-------|--------|
| ⏯ | Play / pause |
| ⏭ | Next track (or skip ahead, see menu) |
| Click the visualizer | Next mode |
| Click and hold the visualizer (5 seconds) | [Fullscreen visualizer](#fullscreen-visualizer) |
| Timeline under the title | Click or drag to seek |
| Mouse wheel on the track name | Volume of the app that plays the music, as in Windows' volume mixer |
| Mouse wheel elsewhere | System volume |
| Right-click | Source, visualizer mode, color theme, [fullscreen visualizer](#fullscreen-visualizer), the most used switches, Settings, Exit |

Scrolling on the track name moves the app's level in Windows' volume mixer by 5% a click. The volume slider inside the app is separate and
stays where it is.

**Settings** in the right-click menu opens a window with everything: which parts and buttons to show, visualizer options, colours
and glow, the sound device to listen to, hiding, position, displays and start with Windows. Changes apply at once, and the preview at the top shows them.

While the player is hidden because nothing is playing, its icon sits near the clock (Windows may put it behind the ^ arrow). Click it to
show the player, or right-click it for the menu. "Playing" means what Windows' media controls report; a paused song counts as not playing.

Settings are saved in `%AppData%\TaskbarEQ\settings.json` (with the previous version beside it, in case the file gets damaged); a small log is in `%LocalAppData%\TaskbarEQ\log.txt`.

## Several displays

Under Settings → Behavior:

* **Displays**: tick every display that should show the player. They all show the same, and all of them work.
* **Move when an app is fullscreen**: pick a display. When a game, video or other app has filled a display with the player for about a second,
  the player shows up on the display you picked. It goes back when the app closes or leaves fullscreen.

The player lives in the taskbar, so a display needs one. In Windows: Settings → Personalization → Taskbar → Taskbar behaviors →
Show my taskbar on all displays. The lists have a shortcut to it if a taskbar is missing. If none of the ticked displays is connected, the player
is on the main one until they are back.

## Fullscreen visualizer

Plays [MilkDrop](https://en.wikipedia.org/wiki/MilkDrop) presets, the visuals known from Winamp, in time with your music. Eight presets are
built in, and you can add thousands more.

![The eight presets that are built in](docs/fullscreen-visualizer.jpg)

> [!WARNING]
> Many presets flash or flicker fast, which may trigger seizures in people with photosensitive epilepsy. Presets are not checked for this.

**Open it** from the right-click menu, or hold the mouse button down on the visualizer for 5 seconds (you can change that in the settings). After about 2 seconds the
player starts to turn into a "keep holding" screen with a bar; let go before the bar is full to cancel.

| Key | Action |
|-----|--------|
| → or Space | Next preset |
| ← | Previous preset |
| Right-click, or M | Choose a preset |
| Esc, or a click | Leave |

**Choose a preset** from the menu that a right-click opens; the visualizer goes on behind it. It shows the folders
of [your own presets](#adding-presets), and the built-in ones in a folder called Default. Click a folder to open it, and the first row to go back; →, ← and
Backspace do the same. Or type to search in all names and folders. Click a preset, or press Enter, to play it. It stays on until you press an arrow key, and
the menu stays open so that you can try others. The switch at the bottom turns changing automatically on or off. Esc, another right-click, or a click next to
the menu closes it.

Settings → Fullscreen visualizer has:

* **Display**: all displays, or just one of them. With one, you can go on working on the others. If you switch to a window
  that the visualizer covers, it closes.
* **Change presets automatically**: a new one every 20 to 35 seconds. Switched off, the preset that was on last stays until you press an
  arrow key.
* **Your own MilkDrop presets**: opens the folder for them.
* **Strength**: how fast it moves and how large the sound waves are.
* **Click and hold time**: how long to hold the visualizer to open this one, from 1 to 10 seconds.

### Adding presets

Put `.milk` files, and the pictures (textures) they use, in `%AppData%\TaskbarEQ\Presets`. To organize them, make folders
inside it, also in one another: the menu shows the same ones. New files count from the next time you open the visualizer. The projectM team collects presets on GitHub (Code → Download ZIP, then unpack it into the folder):

* [MilkDrop's original presets](https://github.com/projectM-visualizer/presets-milkdrop-original), about 550
* [Cream of the Crop](https://github.com/projectM-visualizer/presets-cream-of-the-crop), about 9,800
* [Textures](https://github.com/projectM-visualizer/presets-milkdrop-texture-pack) that many of them need

They aren't included here because most were never released under a license.

It needs a graphics card with a driver for OpenGL 3.3. Presets that don't work are skipped and named in the log.

## Voicemeeter and other audio software

The visualizer normally listens to Windows' default output. If your music goes somewhere else, open Settings → Audio and pick
another device under **Listen to**. This only changes what the visualizer hears, not where your music plays.

* **Outputs**: hears what is sent to that device. For Voicemeeter, start with the one your music app plays to, usually
  *Voicemeeter Input*.
* **Inputs**: hears what that device records. Voicemeeter's virtual outputs (B1, B2...) are listed here; send your music to that
  bus in Voicemeeter. Windows treats inputs as microphones, so it may show its microphone icon, and "Let desktop apps access your
  microphone" must be on in its privacy settings.

The **Sound level** bar on that page shows whether anything arrives. If the chosen device is unplugged, the visualizer uses the default
output until it is back.

## Development

```
dotnet build
dotnet run
```

The version number is in `TaskbarEQ.csproj`. The build downloads its packages from nuget.org (set in `nuget.config`):

| Package | Used for |
|---------|----------|
| [NAudio.Wasapi](https://www.nuget.org/packages/NAudio.Wasapi) (with NAudio.Core) | Listening to outputs and inputs, and app volume |
| Microsoft.Windows.SDK.NET.Ref | Windows' media controls (track info, play/pause) |
| [projectM](https://github.com/projectM-visualizer/projectm) (in `native`, not downloaded) | The fullscreen visualizer |
| Microsoft .NET runtime packs | Included in the published exe |

On GitHub, `.github/workflows/build.yml` runs the tests and builds the exe for every pull request and every push to `main`.
The exe is attached to the run as an artifact.

### Tests

```
dotnet test tests
```

They check the settings file, starting with Windows, the choice between media apps, which displays show the player, which preset and display the fullscreen visualizer picks, app names, and that a slow
sound device never holds up the taskbar. They take about 20 seconds, need no sound device or media app, and leave
your own settings alone. They also run on Linux. The first run downloads the test tools (xUnit) from nuget.org.

They don't cover what only shows on real Windows: docking in the taskbar, real sound and media apps, and the fullscreen
visualizer's picture.

### How it works

* `src/TaskbarWidget.cs` – a layered child window parented to `Shell_TrayWnd` (`Shell_SecondaryTrayWnd` on other displays), drawn with per-pixel alpha so it blends
  into the taskbar. `src/TaskbarProbe.cs` uses UI Automation to find free room between the taskbar icons; it looks
  when windows open, close or switch, and otherwise every 5 seconds.
* `src/TaskbarWidgets.cs` – the player on every display that should show it. `src/DisplayPlan.cs` decides which those are.
* `src/PlayerView.cs` – where everything in the player goes and how it is drawn; also used by the preview in
  `src/SettingsForm.cs` (`src/PlayerPreview.cs`). `src/SettingsControls.cs` has that window's switches and lists.
* `src/ColorThemes.cs` – the color themes, and picking colours out of the album art.
* `src/MediaController.cs` – Windows global media sessions (SMTC) for track info, album art and play/pause/next/seek. `src/MediaSession.cs` – one of those sessions, read only when it is safe to.
* `src/SessionChoice.cs` – which media app the player shows, also when one app plays twice.
* `src/VisualizerPainter.cs` – draws the visualizer modes.
* `src/TitleScroller.cs` – moves titles that don't fit. `src/CoverGlow.cs` – the glow around the album art.
* `src/Fullscreen/` – the fullscreen visualizer. `HoldGesture.cs` is the long press and its bar, `StageWindow.cs` the window on each
  display, `FullscreenShow.cs` the main loop, `PresetLibrary.cs` finds the presets and `PresetPlaylist.cs` picks the next one. `Pace.cs` lowers the resolution on slow graphics chips. `ProjectM.cs` calls projectM, which
  draws one picture, and `OpenGlStage.cs` shows it on every display. `PresetMenu.cs` is the menu for choosing a preset and
  `PresetMenuList.cs` its folders, search and scrolling. `Presets` has the ones that are built in.
* `native/` – the projectM library, and [how it was built](native/README.md). Your own build next to the exe is used instead.
* `src/Native/AudioDevices.cs` – the outputs and inputs to listen to. `src/Native/AppVolume.cs` – finds the sound of the
  music app on any output and changes its volume.
* `src/SpectrumAnalyzer.cs` – NAudio WASAPI capture (loopback for outputs) → two FFTs (a short one for
  fast response, a longer one for bass) → log-spaced bands
  (40 Hz–16 kHz) with Winamp-like instant rise, smooth fall and held peaks. The 30 fps redraw only runs while
  audio is playing, so an idle player uses
  very little CPU.

## Credits

The taskbar-embedding, layout probing and media-session code is adapted from
[TaskbarPlayer](https://github.com/RDirven/TaskbarPlayer) by RDirven, MIT licence.
Sound capture uses [NAudio](https://github.com/naudio/NAudio) by Mark Heath, MIT licence.
The fullscreen visualizer is [projectM](https://github.com/projectM-visualizer/projectm) by the projectM team, LGPL 2.1, which plays presets made for
[MilkDrop](https://www.geisswerks.com/milkdrop/) by Ryan Geiss. All licences are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## License

[MIT](LICENSE), except for the projectM library in `native`, which is under the LGPL 2.1.
