// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed class GuideToken(string text,double weight) : ILegacyBaseSearchSource {
        public string[] Aliases {get;}=new[]{text}.Concat(text.Split(' ',StringSplitOptions.RemoveEmptyEntries)).Take(64).ToArray();
        public double Weight {get;}=weight;
    }

    private sealed class GuideMatch(GuideEntry entry) : ILegacyBaseSearchEntry<GuideToken> {
        internal GuideEntry Entry=>entry;
        public List<GuideToken> Sources {get;set;}=[
            new(entry.title,1),new(entry.summary,.5),new(entry.keywords+" "+entry.legacy,1.5)
        ];
        public bool AbsoluteRight {get;set;}
        public double Similarity {get;set;}
    }

    // Keep legacy directory aliases for local links, without letting a card
    // open an arbitrary path, follow symlinks or launch executable markup.
    private static string GuideName(string? raw) {
        if (string.IsNullOrEmpty(raw) || raw.Length>512 || Path.IsPathFullyQualified(raw))
            throw new IOException("帮助名称无效。");
        var parts=raw.Replace('\\','/').Split('/');
        if (parts.Length>9) throw new IOException("帮助目录嵌套过深。");
        return string.Join("/",parts.Select(Name));
    }

    private static JObject GuideRecord(string folder,string key) {
        string path=Under(folder,key+".json");
        return JObject.Parse(ReadLocalPage(path,16384),new JsonLoadSettings {
            DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error
        });
    }

    private static PageContent ReadHelpPage(string folder,string key,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var record=GuideRecord(folder,key);
        if (record.Value<bool?>("ShowInPublic")==false) throw new IOException("此条目没有公开。");
        if (record.Value<bool?>("IsEvent")!=true)
            return DecodePage(ReadLocalPage(Under(folder,key+".xaml")),token);
        var element=new XElement("MyButton",new XAttribute("Text",record.Value<string>("Title") ?? ""),
            new XAttribute("EventType",record.Value<string>("EventType") ?? ""),
            new XAttribute("EventData",record.Value<string>("EventData") ?? ""));
        var page=DecodePage(element.ToString(SaveOptions.DisableFormatting),token);
        if (page.parts.Count!=1 || page.parts[0].action==null) throw new IOException("不支持此帮助事件。");
        return page;
    }

    private static (int Skipped,List<GuideEntry> Entries) LoadGuideDirectory(string folder,List<GuideEntry> builtins,CancellationToken token) {
        if (!Directory.Exists(folder)) return (0,builtins);
        var records=new List<GuideEntry>();
        var ignores=new List<Regex>();
        int bad=0,seen=0;
        void Walk(string current,int depth) {
            if (depth>8 || seen>=1024) {bad++;return;}
            foreach (var path in Directory.EnumerateFileSystemEntries(current)) {
                token.ThrowIfCancellationRequested();
                if (++seen>1024) {bad++;break;}
                string file=Path.GetFileName(path);
                try {
                    if (file==".helpignore" || file.EndsWith(".helpignore",StringComparison.OrdinalIgnoreCase)) {
                        VerifyNoLinks(path);
                        foreach (string line in ReadLocalPage(path,8192).Split('\n')) {
                            string pattern=line.Split('#',2)[0].Trim();
                            if (pattern.Length==0) continue;
                            if (pattern.Length>256 || ignores.Count>=32) {bad++;continue;}
                            try {
                                ignores.Add(new Regex(pattern,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|
                                    RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(40)));
                            } catch(Exception error) when (error is ArgumentException or NotSupportedException) {bad++;}
                        }
                        continue;
                    }
                    if (file.StartsWith('.')) continue;
                    var real=Under(folder,Path.GetRelativePath(folder,path));
                    if (Directory.Exists(real)) {Walk(real,depth+1);continue;}
                    if (!file.EndsWith(".json",StringComparison.Ordinal) || records.Count>=256) continue;
                    var key=GuideName(Path.GetRelativePath(folder,path)[..^5]);
                    var record=GuideRecord(folder,key);
                    if (record.Value<bool?>("ShowInPublic")==false) continue;
                    string title=record.Value<string>("Title") ?? "";
                    if (title.Length is 0 or >150) throw new IOException("帮助项的名称或文件无效。");
                    if (record.Value<bool?>("IsEvent")==true) _=ReadHelpPage(folder,key,token);
                    else if (!File.Exists(Under(folder,key+".xaml"))) throw new IOException("帮助项的名称或文件无效。");
                    var labels=(record["Types"] as JArray)?.OfType<JValue>().Select(v=>v.Value as string)
                        .OfType<string>().Where(s=>s.Length is >0 and <=64).Distinct().Take(5).ToArray();
                    static string Short(string? text) => text==null ? "":text[..Math.Min(512,text.Length)];
                    records.Add(new("local:"+key,title,Short(record.Value<string>("Description")),
                        labels is {Length:>0} ? labels:["本地"],Short(record.Value<string>("Keywords")),null,null,null,
                        record.Value<bool?>("ShowInSearch")!=false,true,key));
                } catch (Exception e) when (e is IOException or JsonException or ArgumentException or FormatException or
                    UnauthorizedAccessException or InvalidCastException or OverflowException or System.Xml.XmlException) {bad++;}
            }
        }
        Walk(folder,0);
        records.Sort((a,b)=>string.CompareOrdinal(a.id,b.id));
        foreach (var entry in builtins) {
            var alias=(entry.legacy ?? entry.id)+".json";
            try {
                if (ignores.Any(pattern=>pattern.IsMatch(alias) || pattern.IsMatch(alias.Replace('/','\\')))) continue;
            } catch(RegexMatchTimeoutException) {bad++;}
            records.Add(entry);
        }
        return (bad,records);
    }
}
