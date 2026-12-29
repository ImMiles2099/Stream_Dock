using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace StreamDock;

// Only inspect manifests the browser has already fetched. Never follow URLs from them.
internal sealed class StreamManifest
{
    internal const int Limit=524288;
    public int Seconds { get; private set; }
    public int Height { get; private set; }
    public string? Title { get; private set; }
    public string? DashIdentity { get; private set; }
    public Dictionary<string,string?> Variants { get; }=new(StringComparer.Ordinal);
    readonly HashSet<string> fragments=new(StringComparer.Ordinal);
    readonly List<Regex> templates=new();

    public bool ContainsFragment(string url) => fragments.Contains(url) ||
        templates.Count!=0 && MatchesTemplate(new Uri(url).GetLeftPart(UriPartial.Path));

    bool MatchesTemplate(string path) => templates.Any(pattern=>pattern.IsMatch(path));

    static string? Address(Uri root,string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(root,value,out var child) ||
            child.Scheme is not ("http" or "https") || child.UserInfo.Length!=0 ||
            child.AbsoluteUri==root.AbsoluteUri) return null;
        return child.AbsoluteUri;
    }

    static int Round(double seconds) => seconds is >0 and <604800 ? Math.Max(1,(int)Math.Round(seconds)) : 0;
    void Quality(string? value)
    {
        if (int.TryParse(value,out int height) && height is >0 and <=16384)
            Height=Math.Max(Height,height);
    }

    public static StreamManifest? Read(string url,string text)
    {
        if (text.Length>Limit) return null;
        text=text.TrimStart('\uFEFF',' ','\t','\r','\n');
        var result=new StreamManifest();
        var root=new Uri(url);
        if (text.StartsWith("#EXTM3U",StringComparison.Ordinal)) result.Hls(root,text);
        else if (text.StartsWith('<')) {
            try { if (!result.Dash(root,text)) return null; }
            catch (XmlException) { return null; }
        } else return null;
        return result;
    }

    void Hls(Uri root,string text)
    {
        using var reader=new StringReader(text);
        bool variant=false, segment=false, complete=false, valid=true;
        double total=0;
        while (reader.ReadLine() is string line) {
            line=line.Trim();
            if (line.Length==0) continue;
            if (line.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal)) {
                variant=true;
                Quality(Regex.Match(line,@"RESOLUTION=\d+x(\d+)").Groups[1].Value);
            } else if (line.StartsWith("#EXT-X-MEDIA:",StringComparison.Ordinal) && line.Contains("TYPE=AUDIO")) {
                if (Address(root,Attribute(line,"URI")) is string key)
                    Variants[key]=Attribute(line,"NAME");
            } else if (line.StartsWith("#EXT-X-MAP:",StringComparison.Ordinal)) {
                if (Address(root,Attribute(line,"URI")) is string key) fragments.Add(key);
            } else if (line.StartsWith("#EXTINF:",StringComparison.Ordinal)) {
                segment=true;
                if (double.TryParse(line[8..].Split(',')[0],NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out double seconds)) total+=seconds;
                else valid=false;
            } else if (line is "#EXT-X-ENDLIST" or "#EXT-X-PLAYLIST-TYPE:VOD") complete=true;
            else if (!line.StartsWith('#')) {
                if (Address(root,line) is string key) {
                    if (variant) Variants[key]=null;
                    else if (segment && fragments.Count<4096) fragments.Add(key);
                }
                variant=segment=false;
            }
        }
        // A live playlist only contains a sliding window, not the length of the video.
        if (complete && valid && !segment && Variants.Count==0) Seconds=Round(total);
    }

    static string Attribute(string line,string name) =>
        Regex.Match(line,"[:,]"+name+"=\"([^\"]+)\"").Groups[1].Value;

    static double Duration(XAttribute? attribute)
    {
        if (attribute==null) return 0;
        try { return XmlConvert.ToTimeSpan(attribute.Value).TotalSeconds; }
        catch (Exception ex) when (ex is FormatException or OverflowException) { return 0; }
    }

    bool Dash(Uri root,string text)
    {
        using var reader=XmlReader.Create(new StringReader(text),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=Limit
        });
        var mpd=XElement.Load(reader);
        if (mpd.Name.LocalName!="MPD") return false;
        var ns=mpd.Name.Namespace;
        Title=mpd.Element(ns+"ProgramInformation")?.Element(ns+"Title")?.Value;
        if ((string?)mpd.Attribute("type")!="dynamic") {
            Seconds=Round(Duration(mpd.Attribute("mediaPresentationDuration")));
            if (Seconds==0) {
                var periods=mpd.Elements(ns+"Period").Select(p=>Duration(p.Attribute("duration"))).ToArray();
                if (periods.Length>0 && periods.All(s=>s>0)) Seconds=Round(periods.Sum());
            }
        }
        var paths=new List<string>();
        foreach (var e in mpd.Descendants()) {
            switch(e.Name.LocalName) {
                case "AdaptationSet": case "Representation":
                    Quality((string?)e.Attribute("height")??(string?)e.Attribute("maxHeight"));
                    break;
                case "SegmentTemplate": case "SegmentURL": case "Initialization":
                    if (templates.Count>=96 || fragments.Count>=4096) break;
                    var baseUri=root;
                    foreach (var parent in e.Ancestors().Reverse()) {
                        if (parent.Element(ns+"BaseURL") is {} b && Uri.TryCreate(baseUri,b.Value.Trim(),out var next))
                            baseUri=next;
                    }
                    AddSegment(baseUri,(string?)e.Attribute("initialization"));
                    AddSegment(baseUri,(string?)e.Attribute("media")??(string?)e.Attribute("sourceURL"));
                    if (e.Name.LocalName=="SegmentTemplate" && Address(baseUri,(string?)e.Attribute("media")) is string media)
                        paths.Add(media.Split('?')[0]);
                    break;
            }
        }
        // Only group reissued DASH links with the same set of content-specific
        // segment paths. Generic templates like /video/$Number$ are insufficient.
        if (Seconds>0 && paths.Count>=2 && paths.All(p=>Regex.IsMatch(new Uri(p).AbsolutePath,@"\d{6,}")))
            DashIdentity=Seconds+"|"+Height+"|"+string.Join('\n',paths);
        return true;
    }

    void AddSegment(Uri root,string? value)
    {
        if (Address(root,value) is not string key) return;
        if (!key.Contains('$')) {
            if (fragments.Count<4096) fragments.Add(key);
            return;
        }
        if (templates.Count>=96) return;
        // A DASH server can use ordinary filenames like 12.webm for numbered chunks.
        var path=key.Split('?','#')[0];
        if (path.Length>350 || !path.Contains('$')) return;
        var parts=Regex.Split(path,@"\$(?:RepresentationID|Bandwidth|Number|Time)(?:%0\d+d)?\$");
        if (parts.Length is <2 or >10) return;
        var pattern="^"+string.Join(path.Contains("$RepresentationID") ? @"[^/]+" : @"[0-9]+",parts.Select(Regex.Escape))+"$";
        templates.Add(new Regex(pattern,RegexOptions.NonBacktracking));
    }
}
