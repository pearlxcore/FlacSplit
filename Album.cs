using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FlacSplit;

public sealed record OutputFormat(string Label, string Extension, string Encoder, string? Bitrate = null)
{
    public static OutputFormat Flac { get; } = new("FLAC", "flac", "flac");
    public static IReadOnlyList<OutputFormat> Choices { get; } =
    [
        Flac,
        new("MP3 · 320 kbps", "mp3", "libmp3lame", "320k"),
        new("AAC · 256 kbps", "m4a", "aac", "256k"),
        new("WAV · PCM", "wav", "pcm_s32le")
    ];
}

public record Song(int Number,string Title,string Artist,long Start,long End)
{
    public string Name(bool artist, OutputFormat? format = null) => $"{Number:D2} - {Album.Safe((artist ? Artist+" - " : "")+Title)}.{(format ?? OutputFormat.Flac).Extension}";
}
public class Album
{
    public string Title="", Artist="", Genre="", Date="", Audio="";
    public int Rate;
    int sourceBits;
    public List<Song> Songs=new();
    public static string Safe(string value) => string.Concat(value.Take(150).Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'-':c)).TrimEnd(' ','.');
    static async Task<string> Run(string exe,List<string> args,CancellationToken token)
    {
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args) info.ArgumentList.Add(arg);
        using var process=Process.Start(info)!;
        using var registration=token.Register(()=>{try{process.Kill(true);}catch(InvalidOperationException){}});
        var output=process.StandardOutput.ReadToEndAsync();
        var errors=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        if(process.ExitCode!=0) throw new IOException(await errors);
        return await output;
    }
    public static async Task<Album> Load(string path)
    {
        string cue=path.EndsWith(".cue",StringComparison.OrdinalIgnoreCase)?path:
            new[]{path+".cue",Path.ChangeExtension(path,".cue")}.FirstOrDefault(File.Exists)??throw new IOException("Choose the corresponding CUE sheet to identify track times.");
        var album=new Album{Title=Path.GetFileNameWithoutExtension(cue)};
        var rows=new List<(int Number,string Title,string Artist,long Frame)>();
        foreach(var line in await File.ReadAllLinesAsync(cue))
        {
            var parts=line.Trim().Split((char[]?)null,2,StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=2) continue;
            var value=parts[1].Trim().Trim('"');
            var row=rows.LastOrDefault();
            switch(parts[0].ToUpperInvariant())
            {
                case "REM":
                    if(value.StartsWith("GENRE ",StringComparison.OrdinalIgnoreCase)) album.Genre=value[6..].Trim('"');
                    if(value.StartsWith("DATE ",StringComparison.OrdinalIgnoreCase)) album.Date=value[5..].Trim('"');
                    break;
                case "FILE":
                    if(album.Audio!="") throw new IOException("Choose a single-file album CUE.");
                    album.Audio=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(cue)!,Regex.Replace(parts[1],@"\s+\S+$","").Trim('"')));
                    break;
                case "TRACK":
                    var track=Regex.Match(value,@"^(\d+)\s+AUDIO$",RegexOptions.IgnoreCase);
                    if(!track.Success) throw new IOException("Expected an audio track.");
                    rows.Add((int.Parse(track.Groups[1].Value),"Track "+track.Groups[1].Value,album.Artist,-1)); break;
                case "TITLE":
                    if(rows.Count==0) album.Title=value;
                    else rows[^1]=row with {Title=value}; break;
                case "PERFORMER":
                    if(rows.Count==0) album.Artist=value;
                    else rows[^1]=row with {Artist=value}; break;
                case "INDEX":
                    var time=Regex.Match(value,@"^01\s+(\d+):([0-5]\d):(\d\d)$");
                    if(time.Success && int.Parse(time.Groups[3].Value)<75)
                        rows[^1]=row with {Frame=(long.Parse(time.Groups[1].Value)*60+int.Parse(time.Groups[2].Value))*75+int.Parse(time.Groups[3].Value)};
                    break;
            }
        }
        if(rows.Count==0 || rows.Any(r=>r.Frame<0) || rows.Select(r=>r.Number).Distinct().Count()!=rows.Count) throw new IOException("Expected unique tracks with INDEX 01 times.");
        if(cue!=path && !album.Audio.Equals(Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase)) throw new IOException("The CUE references another source file.");
        using var json=JsonDocument.Parse(await Run("ffprobe",["-v","error","-select_streams","a:0","-show_entries","stream=codec_name,sample_rate,duration_ts,time_base,bits_per_raw_sample","-of","json",album.Audio],default));
        var stream=json.RootElement.GetProperty("streams")[0];
        album.Rate=int.Parse(stream.GetProperty("sample_rate").GetString()!);
        if(stream.GetProperty("codec_name").GetString()!="flac" || stream.GetProperty("time_base").GetString()!=$"1/{album.Rate}") throw new IOException("Expected sample-based FLAC audio.");
        if (stream.TryGetProperty("bits_per_raw_sample",out var bits))
            int.TryParse(bits.GetString(),out album.sourceBits);
        long total=stream.GetProperty("duration_ts").GetInt64();
        long Sample(long frame)=>checked((frame*album.Rate+37)/75);
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];
            long end=i+1==rows.Count?total:Sample(rows[i+1].Frame);
            if(Sample(r.Frame)>=end || end>total) throw new IOException("Track indexes exceed the album duration or are out of order.");
            album.Songs.Add(new(r.Number,r.Title,r.Artist,i==0?0:Sample(r.Frame),end));
        }
        return album;
    }
    public async Task Extract(string destination,bool artist,bool cover,Action<int,string> progress,CancellationToken token, OutputFormat? format = null, IReadOnlySet<int>? selectedNumbers = null)
    {
        format ??= OutputFormat.Flac;
        string encoder = format.Encoder;
        if (format.Extension == "wav" && sourceBits > 0)
            encoder = sourceBits <= 16 ? "pcm_s16le" : sourceBits <= 24 ? "pcm_s24le" : "pcm_s32le";
        var tracks = Songs.Where(song => selectedNumbers == null || selectedNumbers.Contains(song.Number)).ToList();
        if (tracks.Count == 0) throw new IOException("Select at least one track.");
        destination=Path.GetFullPath(destination);
        if(Directory.Exists(destination)||File.Exists(destination)) throw new IOException("Choose a new output folder. That name already exists.");
        var stage=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(destination)!,".tracks-"+Guid.NewGuid().ToString("N")));
        try
        {
            for (int index = 0; index < tracks.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var song = tracks[index];
                progress(index,song.Title);
                List<string> args=["-nostdin","-v","error","-n","-i",Audio,"-map","0:a:0","-af",$"atrim=start_sample={song.Start}:end_sample={song.End},asetpts=PTS-STARTPTS","-map_metadata","-1","-map_chapters","-1","-c:a",encoder];
                if (format.Bitrate != null) args.AddRange(["-b:a",format.Bitrate]);
                foreach(var tag in new[]{$"title={song.Title}",$"artist={song.Artist}",$"album={Title}",$"album_artist={Artist}",$"track={song.Number}",$"tracktotal={Songs.Count}",$"date={Date}",$"genre={Genre}"})
                    args.AddRange(["-metadata",tag]);
                args.Add(Path.Combine(stage.FullName,song.Name(artist,format)));
                await Run("ffmpeg",args,token);
            }
            var art=Path.Combine(Path.GetDirectoryName(Audio)!,"Cover.jpg");
            if(cover && File.Exists(art)) File.Copy(art,Path.Combine(stage.FullName,"Cover.jpg"));
            token.ThrowIfCancellationRequested();
            Directory.Move(stage.FullName,destination);
        }
        finally { if(Directory.Exists(stage.FullName)) Directory.Delete(stage.FullName,true); }
    }
}
