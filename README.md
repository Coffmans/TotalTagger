# TotalTagger

Finds and fixes the tags of a whole music library, using online music services.

It opens a folder, lists and plays the audio files in it, looks up their tags, and helps with cleaning up. Changes can be undone.

This is version 3, written from scratch. The original Windows Forms version is [here](https://github.com/Coffmans/TotalTagger/tree/3d78e03); it has bugs that can damage artist, genre and cover tags, so use it with care.

For viewing or editing one file at a time, see [TagDisplay](https://github.com/Coffmans/TagDisplay). Both apps share the same code for reading, saving and playing files.

## Installing

Download the installer from the [releases](https://github.com/Coffmans/TotalTagger/releases). It needs 64-bit Windows 10 or 11, but no administrator rights, and installs for your Windows account only.

The installer is not signed, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**.

Uninstalling keeps your keys and the undo history. To remove those too, delete the `TotalTagger` folder in `%LOCALAPPDATA%`.

## Looking up tags

Select a file and choose **Look up tags** (Ctrl+L). TotalTagger searches these services, which need no key:

- [MusicBrainz](https://musicbrainz.org), with covers from the [Cover Art Archive](https://coverartarchive.org)
- [Deezer](https://www.deezer.com)
- iTunes

These need a free key, which you enter under **More > Settings…**:

| Service | Good for | Key |
|---|---|---|
| [Discogs](https://www.discogs.com) | Vinyl and rare releases | [Personal access token](https://www.discogs.com/settings/developers) |
| [Last.fm](https://www.last.fm) | Songs the others don't have | [API key](https://www.last.fm/api/account/create) |
| [AcoustID](https://acoustid.org) | Recognizing a song by its sound | [Application key](https://acoustid.org/new-application) |

Keys are stored encrypted, so only your Windows account on that computer can read them. On other systems they are forgotten when you close the app.

**Identify by sound** finds out which song a file is, even when it has no tags. When you look up many files, that happens by itself for files that no other service finds.

TotalTagger sends the title, artist and album you search for, never the file itself. AcoustID gets a fingerprint of the sound, from which the music can't be recreated. Each match gets a score for how well its title, artist, album and length fit the file. You see the current and new tags side by side, and only the ones you check are saved. They are checked for you only when the match is strong.

To look up many files, select them first (Ctrl+A selects all). Files of the same album are matched together, so they get tags from the same release. The results are sorted into strong matches, matches that need your review, and files without a match. Nothing is saved until you choose **Save**.

## Cleaning up

- **Missing tags:** the list next to the filter shows only files without a cover, album, title or artist, or files that can't be read. Select them and choose **Look up tags**.
- **Duplicates:** **More > Find duplicates…** finds files with identical audio, whatever their tags say, and files with the same title and artist and about the same length. Files you check go to the Recycle Bin, never straight to deletion, and one of each group always has to stay. This works on Windows, on drives that have a Recycle Bin.
- **Remove all tags:** **More > Remove all tags…** takes every tag and picture out of the selected files. Cart and broadcast (BWF) data in WAV files stays.

## Undoing changes

**More > Undo…** lists the last 100 changes and brings back the tags and covers from before one of them, even after a restart. Files whose tags were all removed become exactly what they were. Files in the Recycle Bin have to be restored from there. It leaves files alone that were changed again since. The old tags are kept in `TotalTagger/Undo` in your local application data folder.

## Building

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). To use Visual Studio, you need the 2026 version.

TagDisplay is included as a Git submodule, so clone with:

```bash
git clone --recurse-submodules https://github.com/Coffmans/TotalTagger.git
```

If you already have a clone, or you switched to this version from an older one, run this instead:

```bash
git submodule update --init
```

Then:

```bash
dotnet run --project src/TotalTagger
```

```bash
dotnet test
```

On Linux and macOS, playback needs VLC to be installed. Identifying by sound needs [fpcalc](https://acoustid.org/chromaprint), next to the app or in the `PATH`. The installer includes it.

### The installer

With [Inno Setup 6](https://jrsoftware.org/isinfo.php) installed, this makes the installer in `artifacts`:

```powershell
.\installer\build.ps1
```

GitHub Actions does the same for every push. To publish a version, set `Version` in `src/TotalTagger/TotalTagger.csproj` and push a tag with the same number, such as `v3.0.0`. That drafts a release with the installer, for you to check and publish.

To include an AcoustID key for all users, add it as a repository secret named `ACOUSTID_KEY`. It identifies the app, and anyone can find it in the installed files.

## Project layout

| Folder | Contents |
|---|---|
| `src/TotalTagger` | The [Avalonia](https://avaloniaui.net) desktop app |
| `src/TotalTagger.Lookup` | Searching the music services, scoring what they find, and finding duplicates |
| `tests/TotalTagger.Tests` | Tests, including the real window run without a display |
| `installer` | The Windows installer |
| `external/TagDisplay` | TagDisplay, fixed at one version. TotalTagger uses its `Core` and `Playback` libraries. |

## License

TotalTagger is licensed under the [Apache License 2.0](LICENSE.txt). The libraries and programs it includes have their own licenses, listed in [THIRD-PARTY-NOTICES.txt](installer/THIRD-PARTY-NOTICES.txt).
