using StreamDock;
using System.Diagnostics;

static class ConversionTests
{
    sealed class Reports(Action<Transfer> action) : IProgress<Transfer>
    {
        public void Report(Transfer value) => action(value);
    }

    public static async Task Local(CancellationToken token)
    {
        var folder=Directory.CreateDirectory("Конвертация "+Guid.NewGuid().ToString("N")[..8]).FullName;
        var source=Path.Combine(folder,"Проверка 100% [1] & ролик.mp4");
        var bytes=File.ReadAllBytes("clip.mp4");
        File.WriteAllBytes(source,bytes);
        var results=new Dictionary<OutputFormat,string>();
        bool advanced=false;
        var progress=new Reports(p=> { if (p.Percent>0) advanced=true; });
        string[] expected={"","aac","aac","aac","opus","mp3","mp3","aac","aac","pcm_s16le","flac","vorbis","opus"};
        foreach (var format in Enum.GetValues<OutputFormat>().Skip(1)) {
            var path=await Transcoder.ConvertAsync(source,folder,format,progress,token);
            var info=await Transcoder.Probe(path,token);
            if (!path.EndsWith("."+format,StringComparison.OrdinalIgnoreCase) || path==source ||
                Math.Abs(info.Seconds-3)>0.3 || info.Audio.Single().Codec!=expected[(int)format] ||
                format.IsAudio()!=(info.Video==null)) throw new Exception($"Invalid {format}: {info}");
            Console.WriteLine($"OK {format} {info.Video?.Codec} {info.Audio[0].Codec} {info.Seconds:0.00}s");
            results.Add(format,path);
        }
        if (!advanced || !File.ReadAllBytes(source).SequenceEqual(bytes)) throw new Exception("Progress or source was lost");
        var wav=results[OutputFormat.WAV];
        var again=await Transcoder.ConvertAsync(wav,folder,OutputFormat.MP3,progress,token);
        if (!again.EndsWith(" (2).mp3") || !File.Exists(results[OutputFormat.MP3])) throw new Exception("Name collision");
        try {
            await Transcoder.ConvertAsync(wav,folder,OutputFormat.MP4,progress,token);
            throw new Exception("Created video from audio");
        } catch (IOException e) when (e.Message.Contains("нет видео")) { }

        var multiple=Path.Combine(folder,"Озвучки.mkv");
        var start=new ProcessStartInfo(Path.Combine(Engine.Bin!,"ffmpeg.exe")) {UseShellExecute=false};
        foreach (var a in new[]{"-v","error","-nostdin","-i",source,"-i",wav,"-map","0:v","-map","0:a","-map","1:a",
            "-metadata:s:a:1","title=Другая дорожка","-c","copy",multiple}) start.ArgumentList.Add(a);
        using var ff=Process.Start(start)!;
        await ff.WaitForExitAsync(token);
        var tracks=await Transcoder.Probe(multiple,token);
        if (tracks.Audio.Length!=2 || !tracks.Audio[1].Label.Contains("Другая дорожка")) throw new Exception("No audio tags");
        var picked=await Transcoder.ConvertAsync(multiple,folder,OutputFormat.WAV,progress,token,tracks.Audio[1].Index);
        if ((await Transcoder.Probe(picked,token)).Audio.Single().Codec!="pcm_s16le") throw new Exception("Wrong audio");

        using var cancel=new CancellationTokenSource();
        var abort=new Reports(p=> { if (p.Percent>0) cancel.Cancel(); });
        try {
            await Transcoder.ConvertAsync(source,folder,OutputFormat.WebM,abort,cancel.Token);
            throw new Exception("Cancellation failed");
        } catch (OperationCanceledException) { }
        if (Directory.GetFiles(folder,".streamdock-*").Length!=0 || Directory.GetFiles(folder,"*.webm").Length!=1)
            throw new Exception("Partial output left behind");
        Console.WriteLine("OK progress, local audio, multiple tracks, duplicate names, cancellation and source preservation");
    }
}
