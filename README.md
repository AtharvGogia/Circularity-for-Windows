<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/media/header-dark.svg">
    <img src="docs/media/header.svg" height="80" alt="Circularity">
  </picture>
</p>

A small file converter for Windows that lives at your cursor. Drag a file, tap right-click (or Shift)
while you're still dragging, and drop it on a button in the wheel that appears.

![Dragging a photo, tapping right-click, opening More, and dropping it on GIF](docs/media/drag.gif)

It's free, your files stay on your PC, and the original is never changed.

[![MIT License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![GitHub Release](https://img.shields.io/github/v/release/AtharvGogia/Circularity-for-Windows?include_prereleases&label=Latest%20Release)](https://github.com/AtharvGogia/Circularity-for-Windows/releases)
[![GitHub Downloads](https://img.shields.io/github/downloads/AtharvGogia/Circularity-for-Windows/total?label=Total%20Downloads)](https://github.com/AtharvGogia/Circularity-for-Windows/releases)
[![winget](https://img.shields.io/winget/v/AtharvGogia.Circularity?label=winget)](https://github.com/microsoft/winget-pkgs/tree/master/manifests/a/AtharvGogia/Circularity)
[![Counted daily users](https://img.shields.io/endpoint?url=https%3A%2F%2Fcircularity-usage.gogiaatharv.workers.dev%2Fbadge&label=Counted%20daily%20users)](#privacy)

## Get Circularity

Download `CircularitySetup-x.y.z.exe` from the
[Releases page](https://github.com/AtharvGogia/Circularity-for-Windows/releases) and run it, or use winget:

```bash
winget install circularity
```

You'll need 64-bit Windows 10 (1809 or later) or Windows 11. It installs just for you, so there's no admin
prompt.

> [!TIP]
> Windows may say "Windows protected your PC" the first time, because the installer isn't code-signed.
> Choose **More info → Run anyway**.

**Don't want to install anything?** Download `Circularity-x.y.z-portable.zip` from the same page, unzip it
anywhere (a USB stick works) and run `Circularity.exe`. It's on [Scoop](https://scoop.sh/) too:

```bash
scoop bucket add circularity https://github.com/AtharvGogia/Circularity-for-Windows
scoop install circularity
```

Circularity tells you when there's a new version. You can also check from the tray icon's menu.

## Using it

1. Start dragging a file, in File Explorer or on the desktop.
2. While still holding the button, **tap right-click** or **press Shift** (handy on a touchpad).
3. Move onto a button and let go. The new file appears next to the original.

Changed your mind? Let go in the middle to cancel. If there are more choices, rest on **More** to see them.

**Rather not drag?** Select your files and press **Ctrl+Alt+C**, or right-click them and choose **Convert
with Circularity** (on Windows 11, it's under "Show more options").

![Selecting a PDF, pressing Ctrl+Alt+C and picking TXT with the arrow keys](docs/media/keyboard.gif)

**Picked the wrong thing?** Choose **Undo** on the notification, and the new file goes to the Recycle Bin.

![Converting holiday.jpg to PNG by mistake, then Undo on the notification: the PNG goes to the Recycle Bin](docs/media/undo.gif)

There's a short welcome the first time, and a full tutorial under **Help** in the tray icon's menu.

## What it can do

| Files | Turn them into | Other tools |
| --- | --- | --- |
| **Pictures**, including iPhone HEIC and SVG | PNG, JPG, WebP, AVIF, GIF, PDF and more | Resize, crop, compress |
| **Videos** | MP4, WebM, MOV, GIF, or just the sound as MP3 | Resize, crop, trim, compress to a size you choose |
| **Audio** | MP3, WAV, FLAC, OGG, M4A | Trim |
| **PDFs** | Pictures or text | Reorder, rotate, delete and split pages, add or remove a password, compress |
| **Markdown, web pages and text files** | PDF (Markdown to HTML too) | Add a password |
| **Word, Excel and PowerPoint files** | PDF and more, with Office or LibreOffice installed | Add a password |

You can also:

- **Combine** several pictures and PDFs into one PDF by dragging them together.
- **Make your own buttons** for a resize or compression you use often.
- **Watch a folder**, so new files in it are converted on their own:

  ![A watched Screenshots folder: a new screenshot lands as a PNG, and a JPG of it turns up by itself](docs/media/watched-folder.gif)

- **Make it yours**, with three wheel styles, light and dark themes, and any accent colour:

  ![The three wheel styles, Classic, Facet and Halo, each hovering PNG and opening More onto GIF](docs/media/styles.gif)

### Two optional helpers

Circularity works with two other free programs if you have them. They're made by other people and aren't
included, but **Settings → Features → Extras** links to their downloads.

- **[LibreOffice](https://www.libreoffice.org/)** converts documents without Microsoft Office, and opens
  Visio, Publisher, and Apple Pages, Numbers and Keynote files.
- **[Tesseract](https://github.com/tesseract-ocr/tesseract)** reads the text in pictures and scanned PDFs,
  and makes scanned PDFs searchable.

### What it can't do well yet

I'm sure there are rough edges I haven't found. These are the ones I know about:

- **Dragging works in the apps on its list**: File Explorer, the desktop, and common browsers and mail apps.
  You can add others in **Settings → General → Apps**. It stays out of the way of full-screen apps, and
  Windows doesn't allow it from apps running as administrator.
- **Some PCs can't save HEIC photos.** Opening them works everywhere.
- **iPhone videos filmed in HDR** can come out a little pale.
- **Animated GIFs** keep only their first frame when you edit them.
- **PDFs can't be turned into Word files.**
- **Handwriting** isn't read well, even with Tesseract.

## Privacy

Your files never leave your PC. Circularity goes online for two things, and you can turn both off in
**Settings → Features**:

- **Checking for updates.** It asks GitHub for the latest release. If you update from inside the app, the
  download is counted too, without anything that identifies you.
- **A daily count of how many people use it.** Once a day it sends a random ID and the version number, like
  `{"id": "3f2b…", "version": "x.y.z"}`. No files, file names, folder paths, or account or computer names,
  and your IP address isn't kept. Turning it off deletes the ID.

On a new install the count starts ticked on the welcome screen, and nothing is sent until you close that
screen. If you had Circularity before 0.8.0, it asks you once and stays off unless you say yes. If you
leave it on, thank you. It really does help to know someone's out there.

The [technical part](#how-the-counts-work) covers where the counts go and how long they're kept.

## A note from me

Hi, I'm Atharv. Thank you for being here.

Circularity began because I saw [Tangerine](https://tangerineformac.com/), a lovely file converter for the
Mac by LEAP STUDIO, and wished I could use something like it on Windows. I wrote Circularity from scratch,
but the idea of converting a file right at your cursor is theirs, and so is the credit. If you're on a Mac,
please give Tangerine a try.

I make this on my own, so things will sometimes break, and I'm still learning as I go. If something goes
wrong, or you have a small "it would be nice if…", I'd love to hear it. **Help → Report a bug** in the tray
menu fills in the technical bits for you, or you can
[open an issue](https://github.com/AtharvGogia/Circularity-for-Windows/issues).

If it saves you even a few minutes, that makes me very happy.

Atharv

## Making your own version?

> [!IMPORTANT]
> **Please do! I'd just ask one kindness: if you share your version with others, give it its own name and
> its own logo.**
>
> - **Name:** "Circularity" can be part of it, with something of your own added, like "Circularity Plus".
> - **Logo:** please try a different design, not only a new colour. Circularity already recolours its own
>   icon to match people's accent colour, so a recoloured one still looks like the original.
>
> This way people always know whose app they're using and who to ask for help. It's a request, not a rule,
> and if your version is just for you, there's nothing to change.

Circularity is open source under the [MIT licence](LICENSE), so you're free to use it, change it and share it.

---

# The technical part

Everything below is for the curious, and for anyone who'd like to build or change Circularity. You don't
need any of it to use the app.

- [How the wheel works](#how-the-wheel-works)
- [Every format and tool](#every-format-and-tool)
- [Results, undo and watched folders](#results-undo-and-watched-folders)
- [Every setting](#every-setting)
- [Why some limits exist](#why-some-limits-exist)
- [The portable version](#the-portable-version)
- [How the counts work](#how-the-counts-work)
- [Build the installer](#build-the-installer)
- [Run it for development](#run-it-for-development)
- [Test it](#test-it)
- [How it's put together](#how-its-put-together)
- [Publishing a release](#publishing-a-release)
- [Bundled software and its licences](#bundled-software-and-its-licences)

## How the wheel works

Circularity is a tray app that watches for a file drag (left button held and moved) with system-wide
low-level hooks. The right-click or Shift press that opens the wheel is swallowed, so the app you're
dragging from never sees it. If Shift was already held when the drag started, the wheel stays out of the
way, so Explorer's own Shift-to-move still works.

The wheel is a real drop target. Dragging off it dismisses it, and the drag carries on as normal.

The ring holds **at most six buttons**, so each stays big enough to aim at without looking. When a
file has more to offer, the bottom one becomes **More**: resting on it fans the rest out into an
arc just outside the wheel, which you drop onto the same way. Everyday formats sit at the top and
on the right; buttons that open a dialog first (Resize, Compress, Crop) always sit to the left of
More, on the ring or at the left end of the arc. The arc holds five; past that, a second
arc opens around it and the two share the buttons, eleven at most. That's the most the wheel
shows: 16 buttons in all, and Settings → Buttons says which ones don't fit. Near the bottom of the
screen, where the arc wouldn't fit, More moves to the top and the arc opens upwards instead. Whichever button you're
on, the middle of the wheel says what it does in full ("Convert to WEBP", "Crop…"), so a long
name shortened on its button is never a guess.

![With four saved buttons, More opens two arcs; the drag crosses the first and drops on Thumb in the second](docs/media/two-arcs.gif)

The wheel animates at your monitor's full refresh rate using your graphics card (around 40 MB of
memory while idle) and comes in **three styles** (Settings → Wheel): **Classic** (the default
translucent ring), **Facet** (matte wedges, a solid centre and a thin accent edge on the button
you're on), and **Halo** (a preview of your file in the middle, ringed by the buttons, with an
accent arc pointing at the highlighted one and the action named below the preview; files without
a preview show their type, and several files show the count and total size).

By default the wheel **adapts to how you use it**: the buttons you use most move to the front,
onto the ring. Turn it off in Settings → Buttons, or set your own order there, which then stays
put. BMP and TIFF are hidden until you turn them on, since few people need them.

While you drag, the label under the file says what letting go will do ("Convert to PNG", or
"Cancel" over the middle), for drags that Windows draws, such as those from File Explorer.

**Without dragging**, the wheel opens at the cursor in click mode: hover and click a button, or use the
arrow keys and Enter. Esc, the centre or clicking elsewhere cancels. Besides Ctrl+Alt+C (which reads the
selection from any File Explorer tab or the desktop) and the right-click menu, **Send to → Circularity**
hands over every selected file at once.

Launching Circularity while it's already running hands the files to the running copy (or, with no
files, opens Settings), so these never start a second copy.

## Every format and tool

- **Images** → PNG, JPG, BMP, GIF, TIFF (Windows Imaging Component), WebP (decoded by Windows,
  encoded by FFmpeg's libwebp), PDF, **AVIF** (encoded by FFmpeg's libaom, keeping transparency),
  **HEIC** (by Windows' own HEIF encoder, so only on PCs with Microsoft's HEVC extension,
  which many have preinstalled; elsewhere the button doesn't appear), and **TXT** (text
  recognition via an optional user-installed Tesseract; see below). **iPhone HEIC/HEIF photos
  and AVIF** are read everywhere: by Windows when it has the codec, otherwise by the bundled
  FFmpeg, so reading them doesn't need the HEVC extension. Photos taken sideways come out the
  right way up.
  **SVG** files are read and drawn with Svg.Skia, keeping transparency. Being vector, small ones
  (icons) come out at 1024 px rather than at their tiny nominal size, and huge ones at most
  4096 px. Anything an SVG links to outside itself (web pictures, fonts, styles, other files) is
  ignored, so converting one never contacts a server.
- **Video** → MP4, WebM, MOV, GIF, MP3 (FFmpeg); reads iPhone HEVC and ProRes videos too
- **Audio** → MP3, WAV, FLAC, OGG, M4A (FFmpeg); reads Apple's CAF, AIFF and Apple Lossless too
- **Resize** (images and video): to a width × height, keeping the aspect ratio (fit inside),
  ignoring it (stretch), or — for images — fitting inside a solid colour, gradient or blurred
  background. Opens a small dialog that shows the resulting size.
- **Compress**:
  - **Images**: by **quality** percentage, or to a **target file size** (e.g. 500 KB), where it
    keeps the highest quality that fits and scales the picture down only if even low quality is
    too big. Saved as JPG (transparent areas become white); the notification shows the size before
    and after.
  - **Videos**: higher quality / balanced / smaller file, or to a **target size** (e.g. 25 MB, with
    buttons for common limits), optionally at a lower resolution (1080p, 720p, 480p). The window
    estimates the result's size. Saved as H.264 MP4, which plays everywhere; a target size that
    would make the picture too blocky lowers the resolution automatically.
  - **PDFs**: light (200 dpi), balanced (150 dpi) or strong (100 dpi). Only the pictures inside are
    re-saved smaller (with PDFium); text and drawings stay exactly as they were. Every page is
    compared with the original afterwards, and if any would look different, the PDF is left alone.
- **Trim** (videos and audio): pick the start and end with sliders or by typing a time, with the
  frame at each cut point shown. **Exact cut** re-encodes so it starts and ends exactly there;
  **quick cut** copies the streams (instant, no quality loss, but a video may start a little early,
  at the previous keyframe).
- **Crop** (images and video): opens an editor with a crop box you can move, resize from any
  corner or edge, or redraw, optionally locked to 1:1, 4:3, 3:2, 16:9 or 9:16. Videos are
  shown as a frame from about one second in. Several files are cropped one after another.
- **Documents**, with nothing extra to install:
  - **PDF** → PNG / JPG (one image per page; several pages go into a `name (pages)` folder) using
    PDFium (the PDF engine in Chrome), and → TXT using PdfPig (with Tesseract reading scanned
    pages that have no embedded text when installed)
  - **Pages** (single unlocked PDFs): opens a page grid to drag pages into a new order, rotate or
    delete them, extract selected pages (`name (pages).pdf`), or split into separate PDFs (one per
    page or every N pages, in a `name (split)` folder) using the bundled qpdf. Your original file
    is never changed.
  - **Protect** (PDFs and any document that converts to PDF): encrypts with a password (AES-256)
    using the bundled qpdf and saves `name (protected).pdf`. For non-PDF documents, converts to
    PDF first in a temporary folder and leaves your original untouched.
  - **Unlock** (password-protected PDFs): saves an unlocked copy as `name (unlocked).pdf` using
    qpdf. Locked PDFs show only Unlock on the wheel.
  - **Markdown** → PDF or HTML, **HTML** → PDF, **TXT** → PDF, laid out by Edge (WebView2), on
    A4 or US Letter depending on your region
- **Documents through Microsoft Office or LibreOffice**, when installed (otherwise these buttons
  don't appear):
  - **Documents** (DOCX / DOC / RTF / ODT) → PDF, DOCX, TXT (Microsoft Word or LibreOffice),
    plus ODT, RTF, EPUB (LibreOffice)
  - **Spreadsheets** (XLSX / XLS / ODS / CSV) → PDF (Microsoft Excel or LibreOffice), plus
    XLSX, ODS, CSV — first sheet only — (LibreOffice)
  - **Presentations** (PPTX / PPT / ODP) → PDF, PNG / JPG (one picture per slide; several slides
    go into a `name (slides)` folder) via Microsoft PowerPoint or LibreOffice, plus PPTX, ODP
    (LibreOffice)
  - **Visio** (VSD / VSDX), **Publisher** (PUB), **Apple Pages / Numbers / Keynote** → PDF
    (plus Keynote → PNG / JPG slides) through LibreOffice

  Microsoft Office stays first for everything it already does, and runs invisibly (leaving any
  open copy alone). LibreOffice (installed, or a portable copy located in Settings) runs
  headlessly in its own isolated profile, one job at a time, with macros disabled and external
  links blocked. Password-protected files fail straight away,
  and a hung job is stopped after 3 minutes.
- **Text recognition through Tesseract**, when installed (otherwise these buttons don't appear):
  - **Images** → **TXT**: reads printed text from any picture Circularity can open (including
    HEIC, WebP, SVG and EXIF-rotated photos), flattening transparency on white and upscaling
    small pictures before reading.
  - **Searchable** (unlocked PDFs): adds an invisible, selectable text layer over scanned pages
    using Tesseract and the bundled qpdf, saving `name (searchable).pdf`. Original page pictures
    stay untouched, and pages that already have selectable text are left alone.
  - **PDF → TXT** (scanned or mixed PDFs): keeps existing text pages as they are and reads
    scanned pages in page order.

  You can pick which of Tesseract's installed languages to use in Settings.
- **Combine** (two or more images and/or PDFs): one PDF with every page, in the order dropped.
- **Your own buttons**: tick "Also add this as a button on the wheel" in a Resize or Compress
  window, and that exact resize or compression becomes a one-click button (named, say,
  "1920×1080" or "Under 25 MB"). These run straight away, without the window. A compression
  button only appears for the kind of file it was made for (a video one for videos, and so on).

## Results, undo and watched folders

Results are saved as new copies next to the original (or in a folder you choose in Settings →
Features): `photo.png`, `photo (resized).jpg`, `photo (cropped).jpg`, `photo (compressed).jpg`,
`scan (combined).pdf`, `report (edited).pdf`, `report (split)`,
`report (protected).pdf`, `report (unlocked).pdf`, `scan (searchable).pdf`, `deck (slides)`, with
` (1)`, ` (2)`... if the name is taken. If the chosen folder isn't
there (an unplugged drive, say), the result goes next to the original instead. The original is never
touched: the wheel always answers the drag with "Copy", never "Move".

While something is running, hover the tray icon to see progress
(`clip.mov → MP4 43% (+2 more)`). **Cancel conversions** in its menu stops everything. A cancelled or
failed job leaves no half-written file behind. You get one notification per drop, with **Open** (the
file, in its usual app), **Open folder** and **Undo** buttons; clicking the notification itself shows
the result in File Explorer.

Converted the wrong thing? **Undo last conversion** in the tray menu (or **Undo** on the
notification) sends that conversion's results to the Recycle Bin, so they can still be restored from
there. Only the most recent conversion can be undone, once. A result you've changed since (edited,
say) is left alone, and the originals are never touched either way. Watched folders keep their own
undo, so they never replace yours: use **Undo** on the watched folder's notification (or **Undo
last watched-folder conversion** in the tray menu when notifications have no buttons).

**Watched folders** (Settings → Features) convert new files on their own: pick a folder and what
to do, like **Convert to JPG** for a Screenshots folder, or one of your resize or compress buttons,
and every new file that lands there gets it, as if you'd dropped it on that button. It waits until a
file has finished arriving (a download or a copy can take a while), leaves partial downloads and
files already there alone, and never converts its own results again, even when they're saved in the
same folder. Files the action doesn't suit (a song in a "Convert to JPG" folder) are skipped.
Subfolders count too if you tick **Subfolders too**, and each folder can be paused.

If something goes wrong that nothing else caught, Circularity keeps running, saves a crash report
(`%LOCALAPPDATA%\Circularity\crashes`) and offers, in a notification, to report it. If the error is
one that ends the program, it starts itself again (unless it had only just started, so a broken start
can't loop) and offers the report then.

## Every setting

![The wheel in different accent colours, dark and light](docs/media/appearance.gif)

Double-click the tray icon (or right-click → **Settings…**) for the following. The wheel preview in
Settings is live: hover and click it, and switch it between image, video, audio and document files.

- **Wheel**: **theme** (same as Windows, following it live, or light or dark, for the wheel and
  every window), **wheel style** (Classic, Facet or Halo), **size** (200–360 px),
  **background opacity** (40–100%), and **accent colour** (presets or any custom colour; the tray
  icon follows it)
- **Buttons**: for each kind of file, move buttons up and down (higher ones get a place on the ring
  first, the rest go behind More), hide the ones you never use, and delete your own buttons. Each
  one says where it ends up. Dialog buttons stay left of More whatever the order. **Adapt to how you
  use it** (on by default) puts the buttons you use most first, until you set an order yourself
- **General**: which **gestures** are on (right-click, Shift, the Ctrl+Alt+C shortcut), **Apps**
  (where drag gestures work: **Only in these apps** by default or **In every app except these**,
  ticking apps on or off, **Add app…**, and **Recently ignored** to add an app that was just
  ignored in one click), **notifications** when conversions finish and when Circularity starts
  (problems always show), and **start at sign-in**: the same Windows sign-in entry the installer's
  checkbox creates, so the two always agree; it also notices (and, when ticked, undoes) "Disabled"
  in Task Manager's Startup apps
- **Features**: where to **save converted files** (next to the original, or a folder you choose),
  **watched folders** (above), **copy converted files to the clipboard** when conversions finish (the files
  themselves, like Ctrl+C in File Explorer, so you can paste them into another folder or app),
  **Extras** (connect an optional user-installed or portable LibreOffice copy, or an optional
  Tesseract install with language checkboxes for text recognition, and turn each on or off),
  and **check for updates automatically**, on by default for new installs: when Circularity starts, or
  every day, 3 days, week or 30 days. A new version is mentioned once, in a notification that opens
  the update window. Also **help count how many people use Circularity** (see
  [Privacy](#privacy))
- **Help**: the tutorial, the welcome guide, and **Report a bug**, which opens a new GitHub issue
  and copies the diagnostics (below) to the clipboard to paste into it. They stay on the clipboard,
  never in the web address, since they include folder paths
- **About**: what Circularity found on this PC (FFmpeg, Office, LibreOffice, Tesseract, WebView2, PDFium, qpdf, Windows) and
  **Copy diagnostics**, which puts that list and the end of the log on the clipboard for a bug report

Changes apply live, with a preview, and are saved to `%APPDATA%\Circularity\settings.json` (or
`Data\settings.json` in portable mode).

## Why some limits exist

- **HEIC**: Windows' HEIF encoder needs Microsoft's HEVC extension. Without it there's no HEIC button, and
  resizing or cropping a HEIC produces a JPG.
- **HDR video**: the bundled FFmpeg has no HDR-to-SDR tone mapping.
- **PDF → DOCX**: Word can do it, but first shows a "Word will now convert your PDF" prompt that an
  invisible Word can't answer. Silencing it means changing a Word option.
- **Markdown/HTML/TXT → PDF** needs the WebView2 runtime. It's part of Windows 11 and most up-to-date
  Windows 10 PCs; without it those buttons don't appear.
- **Windows on Arm** runs the x64 build under emulation. Native Arm64 is planned for 1.0.

## The portable version

The portable version does most things the same way. What's different:

- **Self-contained data**: a `portable.txt` file beside `Circularity.exe` keeps settings, logs,
  crash reports, WebView2 data and the LibreOffice profile inside a `Data` folder next to the app
  (Scoop persists `Data` across updates). Delete `portable.txt` to use the normal per-user folders
  instead.
- **No registry or Explorer hooks**: there is no right-click **Convert with Circularity** /
  **Send to** menu entry and no **Start at sign-in** toggle.
- **Plain notifications**: finished notifications are tray balloons without Open, Open folder or
  Undo buttons; clicking one shows the result in File Explorer, and **Undo** lives in the tray menu
  (including **Undo last watched-folder conversion** after a watched folder runs).
- **Manual updates**: **Check for updates…** still checks GitHub and links to the release page to
  download the new portable zip (or run `scoop update circularity` if installed with Scoop).

## How the counts work

The daily count goes to a small Cloudflare Worker whose code is in [`server/usage`](server/usage). It
keeps one row per ID per day (the day comes from the server's clock) and deletes rows after 90
days. The Worker never reads or stores your IP address, though Cloudflare, which runs it, sees the
address the way any website's host does. The only thing it shows is the totals (people today, this
week, this month, and which versions), which help me see whether anyone's using this.

Downloads from the website, Scoop and the in-app updater go through
`dl.circularity.atharvgogia.in`, a Cloudflare Worker (code in [`server/downloads`](server/downloads))
that sends you on to the file on GitHub and counts the download. It keeps the channel, version,
file, country and whether the request looked like a bot, and nothing else: no IP address, browser
details or identifier. The file itself always comes from GitHub, unchanged. If the Worker is
unreachable, the updater downloads from GitHub directly.

## Build the installer

One command builds everything users need, with .NET, FFmpeg and qpdf included:

```bash
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

It produces, in `artifacts\`:

| Output | What it is | Size |
| --- | --- | --- |
| `artifacts\CircularitySetup-x.y.z.exe` | The installer to hand out | ~76 MB |
| `artifacts\Circularity-x.y.z-portable.zip` | Portable zip (includes `portable.txt` so all data stays in `Data\` beside the exe) | ~102 MB |
| `artifacts\Circularity\Circularity.exe` | The self-contained app folder packed into both the installer and the portable zip | ~250 MB folder |

The installer:

- installs for the current user, so there's no admin prompt, into
  `%LOCALAPPDATA%\Programs\Circularity\Circularity.exe`
- adds a Start menu shortcut and a **Send to** entry, and optionally **Convert with Circularity**
  on files' right-click menu (on by default), starting at sign-in, and a desktop shortcut
- installs Microsoft's WebView2 only on the rare PC that doesn't have it (Windows 11 always does)
- appears in **Settings → Apps** with a normal uninstaller, which also removes the sign-in entry

One-time setup for building it:

```bash
winget install Microsoft.DotNet.SDK.10
```

```bash
winget install JRSoftware.InnoSetup
```

```bash
winget install MSYS2.MSYS2
```

MSYS2 is only needed to compile FFmpeg, which happens once (a few minutes) and is reused after
that; `build\build.ps1 -RebuildFfmpeg` forces a fresh one. That FFmpeg (`build\ffmpeg\build-ffmpeg.sh`)
is a slim LGPL build, 38 MB instead of the usual 230 MB: only the encoders, containers and filters
Circularity uses (including libaom, BSD-licensed, for AVIF), every decoder so it still reads almost
anything, and H.264 encoding through Windows' built-in encoder instead of the GPL x264. Windows'
encoder won't go below its own idea of the least quality, so compressing a video to a size it can't
reach that way makes the picture smaller instead. It needs only DLLs that come with Windows.
Licences for everything bundled are in `build\installer` and ship in the app's `licenses` folder,
listed in `THIRD-PARTY-NOTICES.txt`.

## Run it for development

Needs the .NET 10 SDK, and FFmpeg for video/audio:

```bash
winget install Gyan.FFmpeg
```

The app looks for `ffmpeg.exe` in `FFMPEG_PATH`, next to the app, in a `tools\` folder beside it,
then on `PATH`.

```bash
dotnet run --project src/Circularity
```

That development build lands in `src\Circularity\bin\Debug\net10.0-windows10.0.19041.0\Circularity.exe`
and needs .NET 10 installed; the installer above is what to give other people.

A tray icon appears with a "Circularity is running" notification. Right-click it for
**Settings…**, **Check for updates…**, **Help**, **Pause gestures**, **Cancel conversions**,
**Undo last conversion**, **Open log** and **Exit**.

## Test it

Unit tests cover settings, paths, gesture app rules, button ordering, wheel styles, undo records
and update URL checks (388 tests):

```bash
dotnet test src/Circularity.UnitTests
```

A console smoke harness generates sample video, audio and image files with FFmpeg, runs every
supported conversion, resize, crop and compression through the real queue, and checks the outputs
decode cleanly, have the right pixel sizes, and fit under the requested file size (182 checks). It
also checks naming, unsupported formats, batches, progress and cancellation:

```bash
dotnet run --project src/EngineSmokeTest
```

To test against the slim FFmpeg that ships in the installer, point `FFMPEG_PATH` at it first
(`$env:FFMPEG_PATH = "build\ffmpeg\out\bin\ffmpeg.exe"` in PowerShell).

It can also render the wheel, the settings window and the resize / compress / crop dialogs to
PNGs, to check the look:

```bash
dotnet run --project src/EngineSmokeTest -- --render-previews previews
```

`--render-designs <folder>` renders Classic, Facet and Halo across light and dark themes and runs
contrast and hit-target checks. `--fps-test [--software] [--style classic|facet|halo]` measures
wheel frame intervals across intro, hover, More and outro, and `--bench-wheel` times wheel rebuilds.

And it can do a real drag-and-drop onto the wheel with synthetic mouse input, checking that
dropping on a button picks it and that dragging off dismisses the wheel. **It moves your mouse for
a few seconds**, so keep your hands off it while it runs:

```bash
dotnet run --project src/EngineSmokeTest -- --drag-test
```

`--interaction-test` checks the no-drag ways in: the hand-off between launches, the Ctrl+Alt+C
registration, click mode by keyboard, and reading the selection from a real File Explorer window
(an Explorer window and the wheel flash up briefly; run it with Circularity closed).

`--update-test <installer.exe>` checks the updater against fake GitHub responses (newer / same /
no releases), refuses downloads from anywhere but github.com, rejects a fake installer and accepts
the real one, then asks the real GitHub API once.

`--render-readme-media docs\media` re-renders the GIFs in this README from the real wheel and its
animations (nothing on screen is recorded). `--write-icon src\Circularity\Assets\Circularity.ico`
regenerates the app icon.

The README's header (`docs/media/header.svg` and `header-dark.svg`) is the logo with "Circularity"
set in Poppins SemiBold, the letters stored as outlines so it looks the same without the font.

`--crash-test` runs the app and makes it fail on purpose, on its own thread (it should carry on and
save a report) and on another (it should save a report, end, start itself again and offer the
report); close Circularity first. `--notification-test` shows the real "Done" notification, presses
its Open folder button (through UI Automation, or, on a locked PC, the way Windows does) and checks the
click arrives, then that unregistering leaves nothing in the registry.

`--startup-test` checks the start-at-sign-in toggle against the real registry, then restores
whatever was there before.

Everything the hooks decide is written to `%LOCALAPPDATA%\Circularity\log.txt`.

## How it's put together

| File | What it does |
| --- | --- |
| `GestureHook.cs` | Mouse + keyboard hooks on their own thread; detects right-click or Shift mid-drag and swallows it. |
| `GestureAppRules.cs` | Decides whether the drag gesture is allowed in the app under the cursor, and remembers recently ignored ones. |
| `WheelWindow.xaml(.cs)` | Transparent, never-focused, topmost window; the drop target; dismisses when dragged off. |
| `WheelFramePacer.cs` | Requests a WPF render frame at each display refresh while a wheel animation is running. |
| `WheelView.cs` | Draws the wheel (also used for the live preview in Settings). |
| `WheelView.Designs.cs` | The Facet and Halo wheel styles: colours, layout, aim arc and centre preview. |
| `ShellThumbnail.cs` | Loads Windows shell thumbnails on a background STA thread with a small cache, used by Halo. |
| `Formats.cs` | Which buttons (formats, tools, your own) to offer for the dropped files, in your order, and their icons. |
| `AppPaths.cs` | Decides between portable (`Data\` next to the exe when `portable.txt` is present) and per-user AppData paths. |
| `SettingsWindow.xaml(.cs)` / `Settings.cs` | Settings UI with live preview / the saved settings, presets and button order. |
| `SettingsWindow.GestureApps.cs` | The Apps section of Settings → General: mode, allowed/blocked apps list, and recently ignored apps. |
| `SettingsWindow.Extras.cs` | The Extras section of Settings → Features: detecting, toggling and locating optional LibreOffice and Tesseract installs, plus OCR language choices. |
| `GestureAppPicker.xaml(.cs)` | Dialog for picking a running app or executable to add to the gesture apps list. |
| `PresetNamer.cs` | The "also add this as a button on the wheel" option in the Resize and Compress windows. |
| `DropFeedback.cs` | The label under a dragged file ("Convert to PNG", "Cancel") while it's over the wheel. |
| `Diagnostics.cs` | What was found on this PC, for the About tab and "Copy diagnostics". |
| `ResizeDialog.xaml(.cs)` | Resize options. |
| `CompressDialog.xaml(.cs)` | Image compression options (quality or target size). |
| `VideoCompressDialog.xaml(.cs)` / `PdfCompressDialog.xaml(.cs)` | Video and PDF compression options. |
| `ProtectDialog.xaml(.cs)` / `UnlockDialog.xaml(.cs)` | Password dialogs for protecting PDFs/documents and unlocking password-protected PDFs. |
| `PagesWindow.xaml(.cs)` / `PageThumbGrid.cs` / `PageThumbnailLoader.cs` | Page organizer for PDFs: virtualized thumbnail grid, background PDFium rendering, drag reorder, rotate, delete, extract and split. |
| `TrimDialog.xaml(.cs)` / `Times.cs` | Trim window for videos and audio / reading and writing times like "1:23.4". |
| `CropWindow.xaml(.cs)` | Crop editor. |
| `AppIcon.cs` | Draws the app icon in the accent colour: white or charcoal to stand out on the taskbar, and a simpler design at 32 px and below. |
| `Engine/ConversionQueue.cs` | Background job queue (two at a time): progress, cancellation, per-drop batches, cleanup of failed output. |
| `Engine/Operations.cs` | Convert / resize / crop / compress, and how a resize maps a source size to a new one. |
| `Engine/IConverter.cs` | The interface each backend implements. |
| `Engine/ImageConverter.cs` / `Engine/HeifWriter.cs` | Images via Windows Imaging Component (including EXIF rotation) and HEIC output via Windows' HEIF encoder. |
| `Engine/SvgSafety.cs` | Strips external links and processing instructions from SVGs before rendering. |
| `Engine/FfmpegConverter.cs` | Runs `ffmpeg.exe` for video/audio; reads video sizes, grabs preview frames, parses progress. |
| `Engine/PdfConverter.cs` | PDF → images (PDFium, `Engine/Pdfium.cs`) and text (PdfPig, with OCR fallback for scanned pages); images/PDFs → one PDF (PdfPig). |
| `Engine/Qpdf.cs` / `Engine/PdfProtectConverter.cs` | Bundled `qpdf.exe` runner (stdin args so passwords stay off command lines) and AES-256 PDF Protect/Unlock converter. |
| `Engine/PageArrangement.cs` / `Engine/PdfPagesConverter.cs` | UI-free PDF page order/rotation/undo model and qpdf converter for reordering, rotating, deleting, extracting and splitting pages. |
| `Engine/SlidesConverter.cs` | Turns PPTX / PPT / ODP / KEY decks into one PNG or JPG per slide via PowerPoint or LibreOffice and PDFium. |
| `Engine/WebPdfConverter.cs` | Markdown / HTML / TXT → PDF in a hidden WebView2; Markdown → HTML (Markdig). |
| `Engine/OfficeConverter.cs` | Word / Excel / PowerPoint automation, with the hang and password safeguards. |
| `Engine/LibreOffice.cs` / `Engine/LibreOfficeConverter.cs` | Optional LibreOffice locator and headless converter in an isolated profile, with header checks, CSV detection and macro/link blocking. |
| `Engine/Tesseract.cs` / `Engine/OcrConverter.cs` | Optional Tesseract locator, language discovery and local OCR for image → TXT, scanned PDF → TXT, and scanned PDF → searchable PDF via qpdf overlay. |
| `Engine/ChildProcessJob.cs` | Windows Job Object (`KILL_ON_JOB_CLOSE`) so child processes never outlive Circularity. |
| `Engine/Sta.cs` | Runs work on the single-threaded apartment thread WPF imaging and Office need. |
| `Engine/OutputPaths.cs` | Picks a free output name (or folder) next to the original and reserves it, and remembers every result so watched folders skip them. |
| `Engine/FolderWatcher.cs` | Watched folders: notices new files, waits until they've finished arriving, and batches them. |
| `UndoLastConversion.cs` | "Undo last conversion": separate undo records for your own conversions and watched folders, sent to the Recycle Bin unless changed since. |
| `Theme.cs` | Light / dark / same-as-Windows, for the wheel and the windows. |
| `InstanceChannel.cs` | One running copy; later launches hand their files over a private named pipe. |
| `CrashGuard.cs` | The safety net: saves crash reports, keeps going where it can, restarts after a fatal error. |
| `FinishedToast.cs` | The "Done" notification with Open, Open folder and Undo buttons. |
| `GlobalHotkey.cs` / `ExplorerSelection.cs` | Ctrl+Alt+C, and reading the selected files from Explorer or the desktop. |
| `WelcomeWindow.xaml(.cs)` | The first-run welcome. |
| `TutorialWindow.xaml(.cs)` | The full tutorial: chapters, a wheel to try, and a practice picture. |
| `StartAtSignIn.cs` | The start-at-sign-in toggle (shared with the installer). |
| `App.xaml.cs` / `App.*.cs` | Startup and wiring, split across partial files: tray and notifications (`App.Tray.cs`), gestures and incoming files (`App.Input.cs`), wheel actions (`App.Actions.cs`), tool dialogs (`App.Tools.cs`), batch results and undo (`App.Results.cs`), update and usage timers (`App.Background.cs`), and settings/help windows (`App.Windows.cs`). |
| `UsagePing.cs` | The anonymous daily usage count. |
| `UpdateChecker.cs` / `UpdateWindow.xaml(.cs)` | "Check for updates": GitHub Releases, download, verify, upgrade. |

## Publishing a release

Releases are built and published by hand. CI only builds and tests each push.

1. Set `<Version>` in `src/Circularity/Circularity.csproj` to `x.y.z`.
2. Write the release notes in `docs/releases/x.y.z.md`, ending with a "For developers" section.
3. Build the installer and portable zip with `build\build.ps1`
   (`artifacts\CircularitySetup-x.y.z.exe` and `artifacts\Circularity-x.y.z-portable.zip`).
4. Update `bucket\circularity.json` with the new `version`, `url`
   (`https://dl.circularity.atharvgogia.in/scoop/x.y.z/Circularity-x.y.z-portable.zip`), and the
   SHA-256 of the portable zip from `Get-FileHash artifacts\Circularity-x.y.z-portable.zip -Algorithm SHA256`.
   Keep the file names as they are: the download gateway only serves `CircularitySetup-x.y.z.exe`
   and `Circularity-x.y.z-portable.zip`.
5. Copy the installer to `artifacts\winget-CircularitySetup-x.y.z.exe`. It's the same file; winget's manifest
   points at this copy, so GitHub's download count for it is the winget count.
6. Commit and push, then publish all three files, tagged `vx.y.z`:
   `gh release create vx.y.z artifacts\CircularitySetup-x.y.z.exe artifacts\winget-CircularitySetup-x.y.z.exe artifacts\Circularity-x.y.z-portable.zip --title "Circularity x.y.z" --notes-file docs/releases/x.y.z.md --target <full commit SHA>`

Whatever is written in the release's description is shown in the update window as "what's new".
The repository has to be public for the updater to see releases.

## Bundled software and its licences

The installer bundles third-party components under their own licences (FFmpeg under the LGPL, and others);
they're listed in `build/installer/THIRD-PARTY-NOTICES.txt` and ship in the app's `licenses` folder.

Everything bundled was chosen so that Circularity itself can stay under the MIT licence:

- **FFmpeg** is a custom LGPL build (see [Build the installer](#build-the-installer)). It's a
  separate program Circularity runs, which anyone can swap for their own build. It leaves out x264
  and every other GPL part, since shipping those would bring the GPL's terms into the installer.
  The Gyan "full" FFmpeg suggested for development *is* GPL, so it's fine on your own PC but must
  not be shipped.
- **PdfPig** (Apache-2.0), **qpdf** (Apache-2.0, along with its bundled OpenSSL under Apache-2.0,
  libjpeg-turbo and zlib), **Markdig** (BSD-2-Clause), **PDFium** (BSD-3-Clause / Apache-2.0, plus
  permissive licences for what it bundles), **Svg.Skia** and **SkiaSharp** (MIT, with Skia under
  BSD-3-Clause), the SVG library behind them (Ms-PL) and the **WebView2** SDK (Microsoft's
  redistributable licence) all allow use in an MIT project. Where a bundled library offers a choice
  of licences (FreeType, for instance), it's used under the non-GPL one.
- **PDFsharp** was deliberately not used: from version 6.5 it's AGPL, which would require
  Circularity to be released under the AGPL instead of MIT.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) if you'd like to report a bug, suggest a feature or send a
pull request.
