# TotalTagger

Finds and fixes the tags of a whole music library, using online music services.

**This version is being rebuilt.** It opens a folder, lists and plays the audio files in it, and looks up their tags. Finding duplicates and missing covers is not there yet. The original Windows Forms version is [here](https://github.com/Coffmans/TotalTagger/tree/3d78e03); it has bugs that can damage artist, genre and cover tags, so use it with care.

For viewing or editing one file at a time, see [TagDisplay](https://github.com/Coffmans/TagDisplay). Both apps share the same code for reading, saving and playing files.

## Looking up tags

Select a file and choose **Look up tags** (Ctrl+L). TotalTagger searches these services, which need no account:

- [MusicBrainz](https://musicbrainz.org), with covers from the [Cover Art Archive](https://coverartarchive.org)
- [Deezer](https://www.deezer.com)
- iTunes

It sends them the title, artist and album you search for, never the file itself. Each match gets a score for how well its title, artist, album and length fit the file. You see the current and new tags side by side, and only the ones you check are saved. They are checked for you only when the match is strong.

To look up many files, select them first (Ctrl+A selects all). Files of the same album are matched together, so they get tags from the same release. The results are sorted into strong matches, matches that need your review, and files without a match. Nothing is saved until you choose **Save**.

## Undoing changes

**Undo…** lists the last 100 saves and brings back the tags and covers from before one of them, even after a restart. It leaves files alone that were changed again since. The old tags are kept in `TotalTagger/Undo` in your local application data folder.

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

On Linux and macOS, playback needs VLC to be installed.

## Project layout

| Folder | Contents |
|---|---|
| `src/TotalTagger` | The [Avalonia](https://avaloniaui.net) desktop app |
| `src/TotalTagger.Lookup` | Searching the music services and scoring what they find |
| `tests/TotalTagger.Tests` | Tests, including the real window run without a display |
| `external/TagDisplay` | TagDisplay, fixed at one version. TotalTagger uses its `Core` and `Playback` libraries. |
