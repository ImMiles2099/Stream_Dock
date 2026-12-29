using StreamDock;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
// Local test servers must stay on the loopback interface even with a system proxy.
Environment.SetEnvironmentVariable("NO_PROXY","127.0.0.1,localhost,::1");
var token = timeout.Token;
await MediaToolsTests.Run(token);
if (!Engine.IsWebUrl("https://example.org/a?b=1") ||
    new[] {"file:///example", "https://user:pass@example.org", "https://example.org/\r\nheader", ""}.Any(Engine.IsWebUrl))
    throw new Exception("URL validation failed");
var parsed=Engine.Parse("https://example.org",["progress", "{broken", "{}", "null", "\uFEFF{\"title\":\"ok\",\"formats\":[null,{\"format_id\":\"best\"}]}"]);
if (parsed.Title!="ok") throw new Exception("JSON recovery");
var timed=Engine.Parse("https://example.org",["{\"duration\":3642.9,\"formats\":[{\"format_id\":\"best\"}]}"]);
if (Engine.DurationLabel(timed.Seconds)!="1:00:43" || parsed.Seconds!=0) throw new Exception("Duration parsing");
foreach (string bad in new[]{"","[]","<html>", "null", "{\"formats\":\"bad\"}", "{\"x\":"}) {
    try { Engine.Parse("https://example.org",[bad]); throw new Exception("Invalid JSON accepted"); }
    catch (IOException e) when (e.Message.Contains("JSON")) { }
}
if (!Engine.Explain("ERROR: [x] Unable to download JSON metadata: getaddrinfo failed").Message.Contains("DNS")
    || !Engine.Explain("ERROR: JSONDecodeError").Message.Contains("JSON")
    || !Engine.Explain("ERROR: Connection reset").Message.Contains("прервано")
    || !Engine.Explain("ERROR: Read timed out").Message.Contains("ожидания")) throw new Exception("Error mapping");
Console.WriteLine("OK JSON, error mapping");
const string playlist="https://example.org/streams/index";
if (StreamManifest.Read(playlist,"#EXTM3U\n#EXTINF:8,\na.ts\n")?.Seconds!=0 ||
    StreamManifest.Read(playlist,"#EXTM3U\n#EXTINF:x,\na.ts\n#EXT-X-ENDLIST")?.Seconds!=0 ||
    StreamManifest.Read(playlist,"#EXTM3U\n#EXTINF:7.45,\na.ts\n#EXTINF:7.47,\nb.ts\n#EXT-X-ENDLIST")?.Seconds!=15 ||
    StreamManifest.Read(playlist,"<MPD type='dynamic' mediaPresentationDuration='PT10S'/>")?.Seconds!=0 ||
    StreamManifest.Read(playlist,"<MPD><Period duration='PT1M'/><Period duration='PT2.8S'/></MPD>")?.Seconds!=63 ||
    StreamManifest.Read(playlist,"<MPD><Period>")!=null ||
    StreamManifest.Read(playlist,"<!DOCTYPE MPD><MPD/>")!=null)
    throw new Exception("Invalid HLS or DASH duration");
Console.WriteLine("OK manifest durations, live and malformed playlists");
var bin = Engine.Bin ?? throw new Exception("FFmpeg not found");
Directory.CreateDirectory(".test");
Directory.SetCurrentDirectory(".test");
void Exec(string tool, params string[] parameters) {
    var info = new ProcessStartInfo(Path.Combine(bin,tool+".exe")) { UseShellExecute=false };
    foreach (var p in parameters) info.ArgumentList.Add(p);
    using var proc = Process.Start(info)!;
    proc.WaitForExit();
    if (proc.ExitCode != 0) throw new Exception(tool);
}
Exec("ffmpeg","-v","error","-y","-f","lavfi","-i","testsrc2=size=320x180:rate=15","-f","lavfi","-i","sine=frequency=440","-t","3","-c:v","libx264","-c:a","aac","clip.mp4");
if (args.Contains("--convert")) {
    await ConversionTests.Local(token);
    return;
}
Exec("ffmpeg","-v","error","-y","-i","clip.mp4","-c","copy","-f","hls","stream.m3u8");
Exec("ffmpeg","-v","error","-y","-i","clip.mp4","-an","-c","copy","-f","hls","video.m3u8");
foreach (var (name,rate) in new[]{("one","44100"),("two","48000")})
    Exec("ffmpeg","-v","error","-y","-f","lavfi","-i","sine=frequency=600:sample_rate="+rate,"-t","3","-c:a","aac","-f","hls",name+".m3u8");
File.WriteAllText("master.m3u8","""
    #EXTM3U
    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="dub",NAME="First",LANGUAGE="ru",DEFAULT=YES,AUTOSELECT=YES,URI="one.m3u8"
    #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="dub",NAME="Вторая озвучка",LANGUAGE="ru",DEFAULT=NO,AUTOSELECT=NO,URI="two.m3u8"
    #EXT-X-STREAM-INF:BANDWIDTH=200000,RESOLUTION=320x180,CODECS="avc1.4d401e,mp4a.40.2",AUDIO="dub"
    video.m3u8
    """);
bool dropped=false, resumed=false;
int slowRequests=0;
var speed = new Stopwatch();
Exec("ffmpeg","-v","error","-y","-i","clip.mp4","-map","0:v","-map","0:v","-map","0:a",
    "-c:v","libx264","-b:v:0","250k","-b:v:1","100k","-filter:v:1","scale=160:90","-c:a","aac",
    "-f","dash","manifest.mpd");
using var server = new TcpListener(IPAddress.Loopback,0);
server.Start();
var url = "http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/";
_ = Task.Run(async () => {
    while (!token.IsCancellationRequested) {
        using var client = await server.AcceptTcpClientAsync(token);
        try {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            if (await reader.ReadLineAsync() is not string first) continue;
            var request = first.Split(' ');
            int offset=0;
            while (await reader.ReadLineAsync() is { Length: >0 } header) {
                if (header.StartsWith("Range: bytes=",StringComparison.OrdinalIgnoreCase))
                    int.TryParse(header[13..].Split('-')[0],out offset);
            }
            var path = request[1].TrimStart('/');
            if (path=="slow" && request[0]=="GET") {
                Interlocked.Increment(ref slowRequests);
                await Task.Delay(TimeSpan.FromSeconds(40), token);
            }
            var (mime,bytes) = path switch {
                "clip.mp4" or "broken.mp4" => ("video/mp4",File.ReadAllBytes("clip.mp4")),
                "broken" => ("text/html",Encoding.UTF8.GetBytes("<html><title>Broken</title><video src='/broken.mp4'></video></html>")),
                "master.m3u8" or "video.m3u8" or "one.m3u8" or "two.m3u8" or "stream.m3u8" => ("application/vnd.apple.mpegurl",File.ReadAllBytes(path)),
                "video0.ts" or "one0.ts" or "two0.ts" or "stream0.ts" => ("video/mp2t",File.ReadAllBytes(path)),
                "manifest.mpd" => ("application/dash+xml",File.ReadAllBytes(path)),
                "init-stream0.m4s" or "init-stream1.m4s" or "init-stream2.m4s" or
                "chunk-stream0-00001.m4s" or "chunk-stream1-00001.m4s" or "chunk-stream2-00001.m4s" => ("video/mp4",File.ReadAllBytes(path)),
                _ => ("text/html",Encoding.UTF8.GetBytes("<html><title>Тест</title><video src='/clip.mp4'></video></html>"))
            };
            var status = offset==0 ? "200 OK" : $"206 Partial Content\r\nContent-Range: bytes {offset}-{bytes.Length-1}/{bytes.Length}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {mime}\r\nContent-Length: {bytes.Length-offset}\r\nConnection: close\r\n\r\n"));
            if (request[0]=="HEAD") continue;
            if (path=="broken.mp4" && !dropped) {
                dropped=true;
                await stream.WriteAsync(bytes.AsMemory(0,24576));
                continue;
            }
            if (path=="broken.mp4" && offset>0) { resumed=true; speed.Start(); }
            await stream.WriteAsync(bytes.AsMemory(offset));
        } catch (IOException) {}
    }
});
var progress = new Progress<Transfer>(x => Console.WriteLine(x.Message));
if (args.Contains("--slow")) {
    var before=Stopwatch.StartNew();
    var result=await Engine.Analyze(url+"slow",token);
    if (slowRequests!=1 || before.Elapsed.TotalSeconds<40 || !result.Title.Contains("Тест"))
        throw new Exception("Slow site timed out or retried");
    Console.WriteLine($"OK analysis after {before.Elapsed.TotalSeconds:0.0}s in one request");
}
var multitrack=await Engine.Analyze(url+"master.m3u8",token);
Console.WriteLine(string.Join(", ",multitrack.Voices.Select(v=>v.Label)));
var dub=Engine.MatchVoice(multitrack,"Вторая озвучка")??throw new Exception("Voice matching failed");
var soundtrack=await Engine.Download(multitrack,multitrack.Options.First(),Environment.CurrentDirectory,
    progress,token,new(Voice:dub,Format:OutputFormat.FLAC));
var soundInfo=await Transcoder.Probe(soundtrack,token);
if (soundInfo.Video!=null || soundInfo.Audio.Single().Codec!="flac") throw new Exception("Selected audio export failed");
Exec("ffprobe","-v","error","-show_entries","stream=sample_rate",soundtrack);
var dubbed=await Engine.Download(multitrack with {CaptureLabel="4 серия  ·  "+dub.Name},
    multitrack.Options.First(),Environment.CurrentDirectory,progress,token,new(Voice:dub));
if (!Path.GetFileName(dubbed).StartsWith("4 серия - Вторая озвучка - ")) throw new Exception("Missing episode/dub in filename");
var inspect = new ProcessStartInfo(Path.Combine(bin,"ffprobe.exe")) { UseShellExecute=false,RedirectStandardOutput=true };
foreach (string s in new[]{"-v","error","-show_entries","stream=sample_rate,height",dubbed}) inspect.ArgumentList.Add(s);
using (var probe=Process.Start(inspect)!) {
    var output=probe.StandardOutput.ReadToEnd();
    if (!output.Contains("sample_rate=48000") || !output.Contains("height=180")) throw new Exception(output);
    Console.WriteLine("OK selected Second + video");
}
var broken = multitrack with {Url=url+"broken"};
var recovered=await Engine.Download(broken,broken.Options.First(),Environment.CurrentDirectory,progress,token,new(16384));
if (!dropped || !resumed || !File.ReadAllBytes("clip.mp4").SequenceEqual(File.ReadAllBytes(recovered)))
    throw new Exception($"Resume failed, dropped={dropped}, resumed={resumed}");
if (speed.Elapsed.TotalSeconds<3.6) throw new Exception("Rate limit failed");
Console.WriteLine($"OK Range, 16 KiB/s, {speed.Elapsed.TotalSeconds:0.0}s");
foreach (var suffix in new[]{"manifest.mpd","","stream.m3u8"}) {
    var media = await Engine.Analyze(url+suffix,token);
    Console.WriteLine(media.Title+" "+string.Join(", ",media.Options.Select(o=>o.Label)));
    var choice = suffix=="manifest.mpd" ? media.Options.Single(c=>c.Label.StartsWith("90p")) : media.Options.First();
    OutputFormat[] formats=suffix switch {
        "" => [OutputFormat.Auto,OutputFormat.MP3,OutputFormat.MP4,OutputFormat.WAV],
        "manifest.mpd" => [OutputFormat.Auto,OutputFormat.WebM],
        _ => [OutputFormat.Auto,OutputFormat.MKV]
    };
    foreach (var format in formats) {
        var options=new DownloadSettings(Format:format);
        var path = await Engine.Download(media,choice,Environment.CurrentDirectory,progress,token,options);
        var info=await Transcoder.Probe(path,token);
        if (format!=OutputFormat.Auto && (!path.EndsWith("."+format,StringComparison.OrdinalIgnoreCase) ||
            Directory.Exists(".streamdock-"+options.Id))) throw new Exception("Unexpected output or staging dir "+path);
        if (info.Audio.Length!=1 || format.IsAudio()!=(info.Video==null)) throw new Exception("Track selection "+path);
        Exec("ffprobe","-v","error","-show_entries","stream=codec_name,duration,height",path);
        if (suffix=="manifest.mpd") {
            if (!info.Video!.Label.Contains("×90")) throw new Exception("Height changed");
            Exec("ffmpeg","-v","error","-i",path,"-map","0:v","-map","0:a","-f","null","-");
        }
        if (suffix=="" && format==OutputFormat.Auto && !File.ReadAllBytes("clip.mp4").SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Mismatch");
        Console.WriteLine("OK "+path);
    }
}
using var stop = new CancellationTokenSource(100);
try {
    await Engine.Analyze(url,stop.Token);
    throw new Exception("Expected cancellation");
} catch (OperationCanceledException) { Console.WriteLine("OK cancelled"); }
timeout.Cancel();
