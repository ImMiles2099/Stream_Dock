using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace StreamDock;

public enum OutputFormat { Auto, MP4, MKV, MOV, WebM, AVI, MP3, M4A, AAC, WAV, FLAC, OGG, Opus }

public static class OutputFormats
{
    public static bool IsAudio(this OutputFormat f) => f is OutputFormat.MP3 or OutputFormat.M4A
        or OutputFormat.AAC or OutputFormat.WAV or OutputFormat.FLAC or OutputFormat.OGG or OutputFormat.Opus;
    public static string Label(this OutputFormat f) => f==OutputFormat.Auto ? "Авто" : f.ToString();
    public static string Details(this OutputFormat f) => f switch {
        OutputFormat.Auto => "По выбору загрузчика",
        OutputFormat.MP4 or OutputFormat.MOV or OutputFormat.MKV => "H.264 + AAC",
        OutputFormat.WebM => "VP9 + Opus",
        OutputFormat.AVI => "MPEG-4 + MP3",
        OutputFormat.MP3 => "MPEG Audio",
        OutputFormat.M4A => "Аудио AAC",
        OutputFormat.AAC => "AAC · ADTS",
        OutputFormat.WAV => "PCM · 16 бит",
        OutputFormat.FLAC => "Без потерь",
        OutputFormat.OGG => "Vorbis",
        OutputFormat.Opus => "Ogg Opus",
        _ => throw new ArgumentOutOfRangeException(nameof(f))
    };
}

public sealed record MediaTrack(int Index, string Codec, string Label, bool Default, int Channels=0, string PixelFormat="");
public sealed record MediaInfo(MediaTrack? Video, MediaTrack[] Audio, double Seconds);

public static class Transcoder
{
    static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;

    // Run only the packaged executables (or the configured FFmpeg folder in the desktop edition).
    // No shell parsing of filenames, and local inputs cannot open network protocols.
    static async Task Run(string tool, IEnumerable<string> args, Action<string> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Engine.Bin==null) throw new IOException("Для конвертации нужны FFmpeg и FFprobe.");
        var start=new ProcessStartInfo(Path.Combine(Engine.Bin,tool+".exe")) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process=Process.Start(start) ?? throw new IOException($"Не удалось запустить {tool}.");
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var cancellation=token.Register(Stop);
        var errors=process.StandardError.ReadToEndAsync();
        try {
            while (await process.StandardOutput.ReadLineAsync() is string line) read(line);
            await process.WaitForExitAsync();
            var error=(await errors).Trim();
            token.ThrowIfCancellationRequested();
            if (process.ExitCode==0) return;
            if (error.Contains("No space left",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Недостаточно места в папке сохранения.");
            if (error.Contains("Permission denied",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Нет доступа к файлу или папке. Проверьте права на чтение и запись.");
            if (tool=="ffprobe") throw new IOException("Не удалось прочитать файл. Проверьте формат и целостность.");
            var detail=error.Split('\n',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            throw new IOException($"Ошибка конвертации. {detail ?? "Попробуйте другой формат."}");
        }
        finally {
            if (!process.HasExited) { Stop(); await process.WaitForExitAsync(); }
        }
    }

    public static async Task<MediaInfo> Probe(string input, CancellationToken token)
    {
        if (!File.Exists(input)) throw new FileNotFoundException("Исходный файл не найден.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var json=new StringBuilder();
        try {
            await Run("ffprobe", ["-v","error","-protocol_whitelist","file","-of","json","-show_entries",
                "format=duration:stream=index,codec_type,codec_name,pix_fmt,width,height,channels,duration:stream_disposition=attached_pic,default:stream_tags=language,title",
                "-i",Path.GetFullPath(input)], line=>json.AppendLine(line),timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) {
            throw new IOException("Не удалось прочитать сведения о файле за 45 секунд.");
        }
        try {
            using var doc=JsonDocument.Parse(json.ToString());
            var root=doc.RootElement;
            static string Field(JsonElement e,string key) =>
                e.ValueKind==JsonValueKind.Object && e.TryGetProperty(key,out var v) ? v.ToString() : "";
            static double Duration(JsonElement e) => double.TryParse(Field(e,"duration"),NumberStyles.Float,Invariant,out var d)
                && d>0 && double.IsFinite(d) ? d : 0;
            double seconds=root.TryGetProperty("format",out var fmt) ? Duration(fmt) : 0;
            var audio=new List<MediaTrack>();
            MediaTrack? video=null;
            foreach (var s in root.GetProperty("streams").EnumerateArray()) {
                var index=s.GetProperty("index").GetInt32();
                var codec=Field(s,"codec_name");
                s.TryGetProperty("disposition",out var disposition);
                bool main=Field(disposition,"default")=="1";
                if (Field(disposition,"attached_pic")=="1") continue;
                seconds=Math.Max(seconds,Duration(s));
                if (Field(s,"codec_type")=="video" && (video==null || main && !video.Default)) {
                    var resolution=Field(s,"width")+"×"+Field(s,"height");
                    video=new(index,codec,resolution+" · "+codec.ToUpperInvariant(),main,PixelFormat:Field(s,"pix_fmt"));
                }
                if (Field(s,"codec_type")=="audio") {
                    s.TryGetProperty("tags",out var tags);
                    var name=Field(tags,"title").Replace('\r',' ').Replace('\n',' ').Trim();
                    var language=Field(tags,"language");
                    var label=string.Join(" · ",new[]{(audio.Count+1).ToString(),name,language=="und" ? "" : language,
                        codec.ToUpperInvariant()}.Where(v=>v.Length>0));
                    int.TryParse(Field(s,"channels"),out var channels);
                    audio.Add(new(index,codec,label,main,channels));
                }
            }
            if (audio.Count==0 && video==null) throw new IOException("В файле нет видео или звука.");
            return new(video,audio.OrderByDescending(a=>a.Default).ToArray(),seconds);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) {
            throw new IOException("Не удалось определить дорожки файла.",ex);
        }
    }

    static void VideoArgs(List<string> args, OutputFormat format, MediaTrack track)
    {
        var codec=format switch { OutputFormat.WebM=>"vp9", OutputFormat.AVI=>"mpeg4", _=>"h264" };
        args.AddRange(["-map","0:"+track.Index]);
        if (track.Codec==codec && track.PixelFormat=="yuv420p") {
            args.AddRange(["-c:v","copy"]);
            return;
        }
        args.AddRange(["-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2,format=yuv420p"]);
        if (codec=="vp9") args.AddRange(["-c:v","libvpx-vp9","-crf","31","-b:v","0","-row-mt","1","-cpu-used","4"]);
        else if (codec=="mpeg4") args.AddRange(["-c:v","mpeg4","-q:v","3"]);
        else args.AddRange(["-c:v","libx264","-preset","veryfast","-crf","19"]);
    }

    static void AudioArgs(List<string> args, OutputFormat format, MediaTrack track)
    {
        var codec=format switch {
            OutputFormat.WebM or OutputFormat.Opus => "opus",
            OutputFormat.AVI or OutputFormat.MP3 => "mp3",
            OutputFormat.WAV => "pcm_s16le", OutputFormat.FLAC => "flac",
            OutputFormat.OGG => "vorbis", _=>"aac"
        };
        args.AddRange(["-map","0:"+track.Index]);
        if (codec==track.Codec) args.AddRange(["-c:a","copy"]);
        else {
            if (track.Channels>2 && codec is not ("flac" or "pcm_s16le")) args.AddRange(["-ac","2"]);
            switch(codec) {
                case "mp3": args.AddRange(["-c:a","libmp3lame","-q:a","0"]); break;
                case "aac": args.AddRange(["-c:a","aac","-b:a","192k"]); break;
                case "vorbis": args.AddRange(["-c:a","libvorbis","-q:a","6"]); break;
                case "opus": args.AddRange(["-c:a","libopus","-b:a","160k"]); break;
                default: args.AddRange(["-c:a",codec]); break;
            }
        }
    }

    public static async Task<string> ConvertAsync(string input, string folder, OutputFormat format,
        IProgress<Transfer> progress, CancellationToken token, int? audioIndex=null)
    {
        token.ThrowIfCancellationRequested();
        if (format==OutputFormat.Auto || !Enum.IsDefined(format)) throw new ArgumentException("Выберите формат файла.");
        input=Path.GetFullPath(input);
        folder=Path.GetFullPath(folder);
        string phase="Конвертация в "+format.Label();
        progress.Report(new(null,phase+" · проверка файла…"));
        var source=await Probe(input,token);
        var audio=source.Audio.FirstOrDefault(a=>!audioIndex.HasValue || a.Index==audioIndex);
        if (!format.IsAudio() && source.Video==null)
            throw new IOException("В файле нет видео. Выберите аудиоформат.");
        if (audio==null && (format.IsAudio() || audioIndex.HasValue))
            throw new IOException("В файле нет выбранной звуковой дорожки.");

        Directory.CreateDirectory(folder);
        var extension="."+format.ToString().ToLowerInvariant();
        var temporary=Path.Combine(folder,".streamdock-"+Guid.NewGuid().ToString("N")+".part"+extension);
        var args=new List<string> { "-hide_banner","-nostdin","-loglevel","error","-nostats","-progress","pipe:1",
            "-n","-xerror","-protocol_whitelist","file","-i",input,"-sn","-dn" };
        if (!format.IsAudio()) VideoArgs(args,format,source.Video!);
        if (audio!=null) AudioArgs(args,format,audio);
        if (format is OutputFormat.MP4 or OutputFormat.MOV or OutputFormat.M4A) args.AddRange(["-movflags","+faststart"]);
        if (format==OutputFormat.WAV) args.AddRange(["-rf64","auto"]);
        args.Add(temporary);

        try {
            progress.Report(new(0,phase+"…"));
            await Run("ffmpeg",args,line=>{
                const string key="out_time_us=";
                if (source.Seconds>0 && line.StartsWith(key,StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(key.Length),out var micros)) {
                    var percent=Math.Clamp(micros/10000d/source.Seconds,0,99);
                    progress.Report(new(percent,$"{phase} · {percent:0}%"));
                }
            },token);
            var result=await Probe(temporary,token);
            if ((result.Video!=null)==format.IsAudio() || (audio!=null && result.Audio.Length==0))
                throw new IOException("Не удалось проверить дорожки результата.");
            token.ThrowIfCancellationRequested();
            // The final filename only appears after FFmpeg exits and the output passes verification.
            var stem=Path.GetFileNameWithoutExtension(input);
            if (stem.Length>220) stem=stem[..220];
            for (int n=1; ; n++) {
                var file=Path.Combine(folder,stem+(n==1 ? "" : $" ({n})")+extension);
                try { File.Move(temporary,file,overwrite:false); return file; }
                catch (IOException) when (File.Exists(file) || Directory.Exists(file)) { }
            }
        }
        finally {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
