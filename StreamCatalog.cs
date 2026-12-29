using System.IO;
using System.ComponentModel;
using System.Text.RegularExpressions;

namespace StreamDock;

internal sealed record PlaybackInfo(string? Direct, string[]? Playlists, double Stamp,
    bool Playing, bool Ready, int Duration, string? Episode, string? Season, string? Voice,
    bool Visible, bool Ad, int Height, string? Title)
{
    static string Clean(string? text)
    {
        var s=Regex.Replace(text??"", @"\s+", " ").Trim();
        return s.Length<=72 ? s : "";
    }
    static string Part(string? text, string suffix)
    {
        var label=Clean(text);
        var number=Regex.Match(label,@"(?<!\d)\d{1,4}(?!\d)");
        return number.Success ? number.Value+" "+suffix : "";
    }
    public string EpisodeName => Part(Episode,"серия");
    public string SeasonName => Part(Season,"сезон");
    public string VoiceName => Clean(Voice);
}

public sealed class StreamLink : INotifyPropertyChanged
{
    internal StreamLink(int id,string url,string? referer,string title,string format,long bytes)
    {
        Number=id; Url=url; Referer=referer; Title=title; Format=format;
        var uri=new Uri(url);
        Host=uri.Host;
        if (uri.Segments.Length>=3 && !Path.HasExtension(uri.AbsolutePath)) {
            var dot=Host.IndexOf('.');
            var domain=dot>=0 && Host.IndexOf('.',dot+1)>=0 ? Host[(dot+1)..] : Host;
            MediaGroup=domain+"/"+uri.Segments[1];
        }
        IsAd=AdAddress(uri) || referer!=null && AdAddress(new Uri(referer));
        var name=Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.AbsolutePath));
        var episode=Regex.Match(name,@"(?i)(?:^|[. _-])s([0-9]{1,2})e([0-9]{1,4})(?:$|[. _-])");
        if (episode.Success) {
            Season=int.Parse(episode.Groups[1].Value)+" сезон";
            Episode=int.Parse(episode.Groups[2].Value)+" серия";
            name=name[..episode.Index];
        }
        if (name.Length<=60 && Regex.IsMatch(name,@"[\p{L}]{3}") &&
            !Regex.IsMatch(name,@"(?i)^(index|master|manifest|playlist|video|stream|file|clip|chunklist|main|output|default|media)(?:[-_.]|\d|$)|[a-z0-9]{16}"))
            FileName=name.Replace('_',' ');
        if (!IsPlaylist && bytes>0) Size=bytes<1048576 ? $"{Math.Max(1,bytes/1024)} КБ" : $"{bytes/1048576d:0.#} МБ";
        pageName=CleanTitle(title);
    }

    static bool AdAddress(Uri uri) =>
        Regex.IsMatch(uri.Host,@"(?i)(^|\.)(doubleclick\.net|googlesyndication\.com|adfox\.ru|imasdk\.googleapis\.com)$|(^|\.)(ads|adserver|videoads|vast|preroll)\.") ||
        Regex.IsMatch(uri.AbsolutePath,@"(?i)(?:^|/)(?:ads?|advertisements?|adverts?|videoads?|adserver|preroll|midroll|postroll|vast|vpaid|реклама)(?:[/_.-]|$)");

    static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Contains("://")) return "";
        var text=Regex.Replace(title.Length>256 ? title[..256] : title,@"\s+"," ").Trim();
        text=Regex.Replace(text,@"(?i)\s*(?:\((?:мультсериал|сериал|мультфильм|фильм)\b|смотреть онлайн\b|\d+(?:,\s*\d+)+\s+сезон\b).*$","").Trim(' ','—','-','|');
        if (Regex.IsMatch(text,@"(?i)^(?:(?:video|плеер|player|видео|iframe|embed)(?:\s*\d+)?|[\w.-]+\.[\w-]+(?::\d+)?(?:/.*)?)$")) return "";
        return text.Length>95 ? text[..94]+"…" : text;
    }

    string pageName;
    string mediaName="";
    int height;
    public string Url { get; }
    public string? Referer { get; }
    public string Title { get; private set; }
    public string Format { get; }
    public string Host { get; }
    public string FileName { get; }="";
    public string Size { get; }="";
    internal string? MediaGroup { get; }
    internal bool PossibleFragment { get; set; }
    public int Number { get; internal set; }
    public bool IsPlaylist => Format is "HLS" or "DASH";
    public bool Current { get; private set; }
    public bool IsAd { get; private set; }
    public string State { get; private set; }="";
    public string Episode { get; private set; }="";
    public string Season { get; private set; }="";
    public string Voice { get; private set; }="";
    public int Seconds { get; private set; }
    public string Length => Engine.DurationLabel(Seconds);
    public string TimeLabel => Length=="" ? "—:—" : Length;
    public string Description => Join(Season,Episode,Voice);
    public string EpisodeLabel => Join(Season,Episode);
    public string Name => IsAd ? "Возможная реклама" : PossibleFragment && Seconds==0 ? "Возможный фрагмент" : mediaName!="" ? mediaName :
        !IsPlaylist && FileName!="" ? FileName : pageName!="" ? pageName : FileName!="" ? FileName : "Видео";
    public string Heading => Join((Current ? "● " : "")+"#"+Number, Description,Name);
    public string Details => Join(Format,height>0 ? (IsPlaylist ? "до " : "")+height+"p" : "",Size,Host,IsAd ? FileName : "");
    public string Label => Join(TimeLabel,Heading,Details);
    public string Summary => Join("#"+Number, Length, Description,Name);
    static string Join(params string[] values) => string.Join("  ·  ",values.Where(x=>!string.IsNullOrEmpty(x)));
    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify() => PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));

    internal void PageTitle(string title)
    {
        if (pageName!="" || string.IsNullOrEmpty(title)) return;
        pageName=CleanTitle(title);
        if (pageName=="") return;
        Title=title;
        Notify();
    }

    internal void Metadata(int seconds,int quality,string? title=null)
    {
        if (seconds is >0 and <604800) Seconds=seconds;
        if (quality is >0 and <=16384) height=Math.Max(height,quality);
        if (!string.IsNullOrEmpty(title)) mediaName=CleanTitle(title);
        Notify();
    }

    internal void Describe(PlaybackInfo info)
    {
        var before=Label;
        if (info.Ad) IsAd=true;
        if (!IsAd) {
            if (info.EpisodeName.Length>0) Episode=info.EpisodeName;
            if (info.SeasonName.Length>0) Season=info.SeasonName;
            if (info.VoiceName.Length>0) Voice=info.VoiceName;
            if (pageName=="" && info.Title!=null) PageTitle(info.Title);
        }
        if (info.Duration is >0 and <604800) Seconds=info.Duration;
        if (info.Height is >0 and <=16384) height=Math.Max(height,info.Height);
        if (before!=Label) Notify();
    }

    internal void Update(PlaybackInfo? info, bool confirmed=false)
    {
        if (Current!=(info!=null)) { Current=info!=null; Notify(); }
        State=info==null ? "" : !confirmed ? "Вероятный поток" : !info.Ready ? "Выбран в плеере" :
            info.Playing ? "Воспроизведение" : "Пауза";
    }
}

// Compare full URLs. Different episodes and dubs can share the same path.
internal sealed class StreamCatalog
{
    public List<StreamLink> Links { get; }=new();
    public StreamLink? Active { get; private set; }
    readonly Dictionary<string,string> parents=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> tracks=new(StringComparer.Ordinal);
    readonly HashSet<string> masters=new(StringComparer.Ordinal);
    readonly Dictionary<string,StreamManifest> manifests=new(StringComparer.Ordinal);
    int number;

    public void Clear()
    {
        Links.Clear(); parents.Clear(); tracks.Clear(); masters.Clear(); manifests.Clear(); Active=null; number=0;
    }

    StreamLink? Find(string url) => Links.FirstOrDefault(x=>x.Url==url);
    StreamLink? Resolve(string url) => Find(parents.GetValueOrDefault(url,url));

    public void PageTitle(string title)
    {
        foreach (var link in Links) link.PageTitle(title);
    }

    string? Identity(StreamLink link) => manifests.GetValueOrDefault(link.Url)?.DashIdentity;

    public List<StreamLink> Primary(StreamLink? pinned)
    {
        bool Identified(StreamLink l) => l==Active || l.Seconds>0 || l.Description!="";
        var candidates=Links.Where(x=>!x.IsAd).ToList();
        bool fold=candidates.Count(x=>!Identified(x))>=5;
        var keep=!fold ? [] : candidates.Any(Identified) ?
            candidates.Where(x=>x.IsPlaylist && !Identified(x)).TakeLast(2).ToArray() :
            candidates.OrderByDescending(x=>x.IsPlaylist).Take(3).ToArray();
        // Keep ambiguous and duplicate items in the expanded list. Active and
        // manually selected sources are never displaced by a background reload.
        var seen=new HashSet<(string,string)>();
        if (Active!=null && Identity(Active) is string live) seen.Add((live,Active.Description));
        if (pinned!=null && Identity(pinned) is string manual) seen.Add((manual,pinned.Description));
        var result=new List<StreamLink>();
        foreach (var link in candidates.AsEnumerable().Reverse()) {
            if (link!=Active && link!=pinned) {
                if ((fold || link.PossibleFragment) && !Identified(link) && !keep.Contains(link)) continue;
                if (Identity(link) is string key && (!seen.Add((key,link.Description)) ||
                    link.Description=="" && candidates.Any(x=>x.Description!="" && Identity(x)==key))) continue;
            }
            result.Add(link);
        }
        result.Reverse();
        return result;
    }

    public StreamLink? Add(string url,string? referer,string title,string kind,long size,StreamLink? pinned)
    {
        if (Find(url)!=null || parents.ContainsKey(url)) return null;
        if (kind is "MP4" or "WebM" && manifests.Values.Any(m=>m.ContainsFragment(url))) return null;
        var link=new StreamLink(number+1,url,referer,title,kind,size);
        // CDNs also serve chunks as extensionless URLs from rotating subdomains.
        // Keep these available until the video element or a manifest identifies them.
        if (!link.IsPlaylist && link.MediaGroup!=null)
            link.PossibleFragment=Links.Any(x=>x.IsPlaylist && x.MediaGroup==link.MediaGroup);
        if (Links.Count>=60) {
            var others=Links.Where(x=>x!=Active && x!=pinned);
            var oldest=others.FirstOrDefault(x=>x.IsAd)??others.FirstOrDefault(x=>!x.IsPlaylist && x.Seconds==0);
            if (oldest==null && (!link.IsPlaylist || link.IsAd)) return null;
            Remove(oldest??others.First());
        }
        number=link.Number;
        Links.Add(link);
        return link;
    }

    public StreamLink? RegisterManifest(string url,string text,StreamLink? selected)
    {
        if (Resolve(url) is not {IsPlaylist:true} master || StreamManifest.Read(url,text) is not {} manifest) return null;
        if (manifests.Count<128 || manifests.ContainsKey(url)) manifests[url]=manifest;
        if (master.MediaGroup!=null)
            foreach (var other in Links.Where(x=>!x.IsPlaylist && x.MediaGroup==master.MediaGroup))
                other.PossibleFragment=true;
        if (!tracks.ContainsKey(url)) master.Metadata(manifest.Seconds,manifest.Height,manifest.Title);
        StreamLink? replacement=null;
        foreach (var (key,audio) in manifest.Variants) {
            if (masters.Contains(key) || parents.Count>=4096 || key==master.Url) continue;
            masters.Add(master.Url);
            parents[key]=master.Url;
            if (audio!=null) tracks[key]=audio;
            if (Find(key) is not { } link) continue;
            if (audio==null && link.Seconds>0) master.Metadata(link.Seconds,0);
            if (link==selected) replacement=master;
            Remove(link);
        }
        // Response callbacks are asynchronous. A segment can arrive before its manifest.
        foreach (var fragment in Links.Where(x=>!x.IsPlaylist && manifest.ContainsFragment(x.Url)).ToArray()) {
            if (fragment==selected) replacement=master;
            Remove(fragment);
        }
        return replacement;
    }

    void Remove(StreamLink link)
    {
        if (link==Active) { link.Update(null); Active=null; }
        Links.Remove(link);
        if (!parents.ContainsKey(link.Url)) manifests.Remove(link.Url);
        masters.Remove(link.Url);
        foreach (var key in parents.Where(p=>p.Value==link.Url).Select(p=>p.Key).ToList()) {
            parents.Remove(key);
            tracks.Remove(key);
            manifests.Remove(key);
        }
        if (link.Number==number) number=Links.Count>0 ? Links.Max(x=>x.Number) : 0;
    }

    public void Observe(IEnumerable<PlaybackInfo> samples,StreamLink? pinned)
    {
        StreamLink? best=null;
        foreach (var sample in samples.OrderByDescending(s=>s.Playing).ThenByDescending(s=>s.Visible)
            .ThenByDescending(s=>s.Ready).ThenByDescending(s=>s.Stamp)) {
            var item=sample;
            var direct=string.IsNullOrEmpty(item.Direct) ? null : Resolve(item.Direct);
            if (direct==null && !string.IsNullOrEmpty(item.Direct)) continue;
            var recent=item.Playlists?.FirstOrDefault(p=>!string.IsNullOrEmpty(p) && Resolve(p)!=null);
            var link=direct??(recent==null ? null : Resolve(recent));
            // Some DASH players load an extensionless manifest in a worker. Only
            // infer the source if a single manifest matches the actual duration.
            if (link==null && item.Duration>0 && !item.Ad) {
                var matches=Links.Where(x=>x.IsPlaylist && !x.IsAd && x.Seconds>0 &&
                    Math.Abs(x.Seconds-item.Duration)<=1).ToArray();
                if (matches.Length==1) link=matches[0];
                else if (matches.Length>1 && Identity(matches[0]) is string key && matches.All(x=>Identity(x)==key))
                    link=matches[^1];
            }
            if (link==null) continue;
            var audio=item.Playlists?.FirstOrDefault(p=>!string.IsNullOrEmpty(p) && tracks.ContainsKey(p) && parents[p]==link.Url);
            if (audio!=null && item.VoiceName.Length==0) item=item with { Voice=tracks[audio] };
            // Controls often change before the new video request starts.
            if (Changed(link.Episode,item.EpisodeName) || Changed(link.Season,item.SeasonName) ||
                (direct==null && audio==null && Changed(link.Voice,item.VoiceName))) continue;
            if (direct==null && item.Duration>0 && link.Seconds>0 && Math.Abs(item.Duration-link.Seconds)>2) continue;
            link.Describe(item);
            if (link.IsAd || best!=null || !(item.Visible || item.Playing)) continue;
            var confirmed=direct!=null || (recent!=null && parents.ContainsKey(recent)) ||
                (masters.Contains(link.Url) && (item.EpisodeName!="" || item.VoiceName!=""));
            if (confirmed && masters.Contains(link.Url) && item.EpisodeName!="" && item.VoiceName!="") {
                var previous=Links.FirstOrDefault(x=>x!=link && x!=pinned && masters.Contains(x.Url) &&
                    x.Host==link.Host && x.Title==link.Title && x.Season==item.SeasonName &&
                    x.Episode==item.EpisodeName && x.Voice==item.VoiceName);
                if (previous!=null) {
                    int oldNumber=previous.Number;
                    Remove(previous);
                    link.Number=oldNumber;
                    number=Links.Max(x=>x.Number);
                }
            }
            best=link;
            link.Update(item,confirmed);
        }
        if (Active!=best) Active?.Update(null);
        Active=best;
    }

    static bool Changed(string previous,string current) => previous.Length>0 && current.Length>0 && previous!=current;
}
