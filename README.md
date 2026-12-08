# FlacSplit

FlacSplit is a Windows desktop app that uses a CUE sheet to split a single FLAC album into named, tagged tracks.

![FlacSplit showing track selection and output filenames for Awake](screenshots/FlacSplit.png)

## Run from source

Install the .NET 10 SDK and FFmpeg on Windows. Make sure `ffmpeg` and `ffprobe` are on your PATH, then run this command from the repository folder.

```powershell
dotnet run --project FlacSplit.csproj
```

## Split an album

1. Click **Open FLAC or CUE** and choose the album’s CUE sheet or its matching FLAC file.
2. Select the tracks to export. Each keeps its original track number.
3. Choose FLAC, MP3, AAC (.m4a), or WAV. For MP3 and AAC, choose a bitrate.
4. Preview the filenames, optionally copy the album’s `Cover.jpg`, and choose a new output folder.
5. Click **Extract tracks**.
