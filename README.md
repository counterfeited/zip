# FlowCut

A WinUI 3 video cutter built on FFmpeg.

## Features

* **Simple mode** (default): a video player with one trim bar and a Save a copy button. Save fast with no quality loss, or with exact frames.
* **Advanced mode** (turn it on in Settings): multiple segments, a zoomable timeline with keyframe markers, frame and keyframe stepping, snapshots, merging, and video, audio-only or GIF output with codec, quality and GPU encoding options.
* **Extras** (Advanced mode): text overlay, blur, pixelate, speed, brightness, contrast, saturation, black & white, rotate, flip, fade in, fade out, volume, normalize loudness, remove audio, background music.
* **Projects**: drop or open another video while one is open and choose to add it to the current video as one project. Cut and export across all of its videos as a single timeline.
* **Delete**: move the current video to the Recycle Bin, with a confirmation.
* **Open with**: FlowCut registers for common video and audio formats. Opening more files while it's running adds them as tabs in the same window.
* **Lossless cuts** copy the original streams. **Frame-accurate cuts** re-encode, and any extra turns that on automatically.

## Keys

| Key | Action |
|---|---|
| Space | Play or pause |
| Left / Right | Previous or next frame |
| Shift+Left / Right | Previous or next keyframe (Advanced), or 5 seconds (Simple) |
| Ctrl+Left / Right | Previous or next video in the folder |
| I / O | Set start / end |
| S | Split |
| N | New segment |
| P | Play segment |
| C | Snapshot |
| Ctrl+O | Open |
| Ctrl+E | Export |
| Double-click video | Toggle full screen |
| Esc | Exit full screen |

## Credits

Based on [LosslessCut](https://github.com/mifi/lossless-cut) by Mikael Finstad
