<p align="center"><img src="docs/logo.svg" alt="zip logo" width="280"></p>

## install

download the `.msi` from [releases](https://github.com/counterfeited/zip/releases/latest).

needs 64-bit windows 10 (1809) or later and [ffmpeg](https://ffmpeg.org), which the installer can get for you.

## features

**simple mode**

* trim bar
* exact, smart or lossless cuts
* tabs

![simple mode](docs/simple.png)

**advanced mode**

* multiple segments, joined or exported separately
* timeline with thumbnails, waveform and keyframes
* projects with several videos
* video, audio and gif export
* gpu encoding
* snapshots

![segments and export](docs/segments.png)

**effects**

* text, blur, pixelate, look, crop, rotate, flip
* speed, fade
* volume, normalize, music

![text effect](docs/text.png)

| cuts | accuracy | re-encodes |
|---|---|---|
| exact | frame | everything |
| smart | frame | only around cuts (h.264 and hevc) |
| lossless | keyframe | nothing |

## shortcuts

| key | action |
|---|---|
| space | play or pause |
| j / k / l | back 5 seconds, pause, play faster |
| left / right | previous or next frame |
| shift+left / right | 5 frames |
| ctrl+shift+left / right | 5 seconds |
| alt+left / right | previous or next keyframe |
| up / down | previous or next cut |
| home / end | start or end of the video |
| i / o | set start or end |
| ctrl+k, ctrl+b, ctrl+\\, s | split |
| n | new segment |
| delete, backspace, shift+delete | remove segment or effect |
| ctrl+shift+space, p | play segment |
| ctrl+z | undo |
| ctrl+shift+z, ctrl+y | redo |
| = / - | zoom |
| \\, shift+z | zoom to fit |
| ctrl+shift+e, c | snapshot |
| m | mute |
| f11, f, ctrl+f, ctrl+`` ` `` | full screen |
| ctrl+o, ctrl+i | open |
| ctrl+s / ctrl+shift+s | save project or save as |
| ctrl+m, ctrl+e | export |
| ctrl+left / right | previous or next video in the folder |
| ctrl+tab / ctrl+shift+tab | next or previous tab |
| ctrl+w, ctrl+f4 | close tab |
| ctrl+, | settings |

## build

needs the [.net 10 sdk](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
installer\build.ps1
```

## credits

<table>
<tr><td>icons</td><td><a href="https://lucide.dev">lucide</a></td></tr>
<tr><td>font</td><td><a href="https://github.com/itfoundry/Poppins">poppins</a></td></tr>
</table>
