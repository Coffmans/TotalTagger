# TotalTagger

Finds and fixes the tags of a whole music library, using online music services.

**This version is being rebuilt and cannot look up or change tags yet.** It opens a folder, lists the audio files in it and plays them. The original Windows Forms version is [here](https://github.com/Coffmans/TotalTagger/tree/3d78e03); it has bugs that can damage artist, genre and cover tags, so use it with care.

For viewing or editing one file at a time, see [TagDisplay](https://github.com/Coffmans/TagDisplay). Both apps share the same code for reading, saving and playing files.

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
| `tests/TotalTagger.Tests` | Tests, including the real window run without a display |
| `external/TagDisplay` | TagDisplay, fixed at one version. TotalTagger uses its `Core` and `Playback` libraries. |
