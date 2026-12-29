// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const int PageLimit = 1024*1024;
    private static readonly UTF8Encoding PageEncoding = new(false,true);
    private sealed record PagePart(string kind,string text,string title,string detail,string? argument,
        string? action,string? source,bool collapsed,bool toggle,bool warning,bool horizontal,
        bool bold,double? size,List<PagePart> children);
    private sealed record PageContent(List<PagePart> parts,int omitted);
    private sealed record GuideEntry(string id,string title,string summary,string[] groups,string keywords,
        string? route,string? web,string? body,bool searchable,bool local,string? legacy=null);

    private static Uri PageURL(string address) {
        if (address.Length>2048 || address.Any(char.IsControl) || !Uri.TryCreate(address,UriKind.Absolute,out var url) ||
            url.Scheme!="https" || url.UserInfo.Length!=0 || url.Host.Length==0 || url.IsLoopback || !string.IsNullOrEmpty(url.Fragment))
            throw new IOException("请使用有效的 HTTPS 地址。");
        // Three presets in the upstream home catalog are hosted on the
        // gallery's non-default HTTPS port. Keep all other origins on 443.
        if (IsHomeGallery(url.IdnHost,url.Port) && url.AbsolutePath.StartsWith("/d/",StringComparison.Ordinal)) return url;
        return FileAddress(url.AbsoluteUri);
    }

    // macOS renders a static data tree. No XamlReader, code-behind, reflection,
    // scripts, file events, data binding or dynamic object creation.
    private static PageContent DecodePage(string content,CancellationToken token) {
        if (content.Length>PageLimit || content.IndexOf('\0')>=0)
            throw new IOException("主页文件为空或超过 1 MiB。");
        content=content.TrimStart('\uFEFF',' ','\t','\n','\r');
        if (content.StartsWith("<?xml ",StringComparison.Ordinal) && content.IndexOf("?>",StringComparison.Ordinal) is >0 and <128)
            content=content[(content.IndexOf("?>",StringComparison.Ordinal)+2)..];
        var wrapper="<Root xmlns:local=\"clr-namespace:PCL\" xmlns:wpf=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"+
            content+"</Root>";
        using var reader=XmlReader.Create(new StringReader(wrapper),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=PageLimit+256,
            IgnoreComments=true,IgnoreProcessingInstructions=true
        });
        int count=0,omitted=0;
        while (reader.Read()) {
            token.ThrowIfCancellationRequested();
            if (reader.Depth>24 || reader.NodeType==XmlNodeType.Element && ++count>1800)
                throw new IOException("卡片嵌套过深或控件太多。");
        }
        var xml=XElement.Parse(wrapper);
        string Expand(string text) {
            var now=DateTime.Now;
            return text.Replace("{date}",now.ToString("yyyy/M/d")).Replace("{time}",now.ToString("HH:mm"))
                .Replace("{pcl_version}",typeof(Host).Assembly.GetName().Version?.ToString(3)??"")
                .Replace("{pcl_branch}","PCL Living Fork").Replace("{pcl_build_type}","macOS");
        }
        List<PagePart> Parts(XElement parent) {
            var collection=new List<PagePart>();
            foreach (var element in parent.Elements()) {
                token.ThrowIfCancellationRequested();
                string raw=element.Name.LocalName;
                string? kind=raw switch {
                    "StackPanel" or "DockPanel" or "Grid" or "Border" or "WrapPanel" or "ScrollViewer" or "UniformGrid" or "GroupBox"
                    or "FlowDocument" or "FlowDocumentScrollViewer" or "Section" or "List" or "ListItem" or "ContentControl" => "stack",
                    "MyCard" or "LauncherMarkupCard" or "Expander" => "card",
                    "TextBlock" or "Label" or "Paragraph" or "Run" or "Span" or "Bold" or "Underline" or "Italic" => "text",
                    "MyHint" or "LauncherMarkupNotice" => "hint",
                    "MyListItem" or "LauncherMarkupListItem" => "item",
                    "MyButton" or "Button" or "MyTextButton" or "MyIconButton" or "MyIconTextButton" or
                    "LauncherMarkupButton" or "LauncherMarkupTextButton" or "LauncherMarkupIconTextButton" => "button",
                    "MyTextBox" or "TextBox" or "LauncherMarkupTextBox" => "input",
                    "Image" or "MyImage" or "LauncherMarkupImage" => "image",
                    "Separator" or "Line" => "separator",_=>null
                };
                if (kind==null) {
                    if (raw is not ("RowDefinition" or "ColumnDefinition" or "Grid.RowDefinitions" or "Grid.ColumnDefinitions"
                        or "StackPanel.Resources" or "Style" or "ControlTemplate"))
                        omitted++;
                    continue;
                }
                if (((string?)element.Attribute("Visibility")) is "Collapsed" or "Hidden") continue;
                string Attr(string key) => (string?)element.Attribute(key) ?? "";
                bool Flag(string key) => bool.TryParse(Attr(key),out var flag) && flag;
                string Line(string s,int max=8192) => Expand(string.Concat(s.Take(max)));
                string label=Attr("Text");
                if (label.Length==0) label=Attr("Content");
                if (label.Length==0 && kind is "button" or "item" or "hint") label=element.Value.Trim();
                if (label.Length==0 && kind=="text")
                    label=string.Concat(element.DescendantNodes().Select(n=>n switch {
                        XText t=>t.Value, XElement e when e.Name.LocalName=="LineBreak"=>"\n",
                        XElement e when e.Name.LocalName=="Run"=>e.Attribute("Text")?.Value, _=>""
                    })).Trim();
                string title=Attr("Title");
                if (title=="") title=Attr("Header");
                var children=kind is "stack" or "card" ? Parts(element):[];
                if (kind=="text" && element.Descendants().Any(e=>e.Attribute("EventType")!=null))
                    children=Parts(element);
                string? action=Attr("EventType"),arg=Attr("EventData");
                if (arg.Length>2048 || arg.Any(char.IsControl) || arg.Contains('{')) action=null;
                action=action switch {
                    "打开网页" when Uri.TryCreate(arg,UriKind.Absolute,out var url) && url.Scheme=="https" && url.UserInfo=="" => "link",
                    "切换页面" => "page","刷新主页" or "刷新页面" or "刷新帮助" => "refresh",
                    "复制文本"=>"copy","弹出窗口" or "弹出提示"=>"info","检查更新"=>"update",
                    "打开帮助"=>"help","启动游戏" when arg is @"\current" or "" => "launch",
                    "启动游戏" when arg.Length<=80 && arg.All(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') => "version",
                    "今日人品"=>"luck",_=>null
                };
                if (action==null) {
                    if (Attr("EventType")!="") omitted++;
                    arg=null;
                }
                string? image=Attr("Source");
                if (!Uri.TryCreate(image,UriKind.Absolute,out var asset) || asset.Scheme!="https" ||
                    asset.UserInfo!="" || asset.IsLoopback || image.Length>2048) image=null;
                string info=kind=="input" ? Attr("HintText"):Attr("Info");
                if (children.Count==0 && kind=="stack") continue;
                collection.Add(new(kind,Line(label),Line(title,240),Line(info,600),arg,action,image,
                    Flag("IsSwapped") || Flag("IsSwaped"),Flag("CanSwap") || raw=="Expander",Flag("IsWarn"),
                    Attr("Orientation")=="Horizontal",Attr("FontWeight") is "Bold" or "SemiBold" || raw=="Bold",
                    double.TryParse(Attr("FontSize"),out double size) && double.IsFinite(size) ? Math.Clamp(size,11,26):null,
                    children));
            }
            return collection;
        }
        var parts=Parts(xml);
        if (parts.Count==0) throw new IOException("没有可显示的静态卡片，请检查文件格式。");
        var page=new PageContent(parts,omitted);
        if (Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(page))>6*PageLimit)
            throw new IOException("卡片内容过大。");
        return page;
    }

    private static string ReadLocalPage(string file,int limit=PageLimit) {
        if (!Path.IsPathFullyQualified(file)) throw new IOException("请重新选择本机文件。");
        var parent=Root(new JObject{["root"]=Path.GetDirectoryName(file)});
        using var stream=ReportSource.Read(parent,Path.GetFileName(file),long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("本地卡片必须是普通文件。");
        if (stream.Length is <=0 || stream.Length>limit) throw new IOException("本地卡片超过大小限制或没有内容。");
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        return PageEncoding.GetString(bytes);
    }
    private static async Task<string> ReadOnlinePage(Uri url,CancellationToken token) {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Accept.ParseAdd("application/xml, text/plain, text/xml, application/json");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(16));
        using var response=await MirrorNodes.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength>PageLimit) throw new IOException("联网卡片超过 1 MiB。");
        await using var source=await response.Content.ReadAsStreamAsync(timeout.Token);
        using var memory=new MemoryStream();
        var block=new byte[65536];
        int count;
        while ((count=await source.ReadAsync(block,timeout.Token))>0) {
            if (memory.Length+count>PageLimit) throw new IOException("联网卡片超过 1 MiB。");
            memory.Write(block,0,count);
        }
        return PageEncoding.GetString(memory.GetBuffer(),0,checked((int)memory.Length));
    }

    static async Task<object> Homepage(JObject input,CancellationToken token) {
        var root=Root(input);
        var folder=Under(root,"Home");
        string defaultFile=Under(folder,"Custom.xaml");
        var action=input.Value<string>("action");
        if (action=="image" && input.Value<bool?>("approved")==true) {
            byte[] bytes=await PageImage(input.Value<string>("url") ?? "",MirrorNodes,token);
            return new {bytes};
        }
        if (action is "folder" or "example") {
            Directory.CreateDirectory(folder);
            if (action=="folder") return new{path=folder};
            var example=Under(folder,"Custom.example.xaml");
            using var stream=new FileStream(example,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(Encoding.UTF8.GetBytes("""
                <local:MyCard Title="我的主页" CanSwap="True">
                   <StackPanel>
                      <TextBlock Text="PCL Living Fork {pcl_version} · {date}" FontWeight="Bold" />
                      <local:MyListItem Title="下载游戏" Info="选择版本与组件" EventType="切换页面" EventData="Download" />
                      <local:MyButton Text="帮助" EventType="打开帮助" />
                   </StackPanel>
                </local:MyCard>
                """));
            return new {path=example};
        }
        if (action=="local") {
            string file=input.Value<string>("path") is {Length:>0} path ? path:defaultFile;
            if (Path.GetExtension(file).ToLowerInvariant() is not (".xaml" or ".xml")) throw new IOException("请选择 XML 或 XAML 文件。");
            return DecodePage(ReadLocalPage(file),token);
        }
        if (action=="help") return ReadHelpPage(Under(root,"Help"),GuideName(input.Value<string>("name")),token);
        if (action=="webHelp" && input.Value<bool?>("approved")==true) {
            var link=PageURL(input.Value<string>("url")??"");
            if (!link.AbsolutePath.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
                throw new IOException("联网帮助应指向 HTTPS 的 JSON 目录项。");
            var meta=JObject.Parse(await ReadOnlinePage(link,token));
            if (meta.Value<bool>("IsEvent")) throw new IOException("不直接执行联网帮助的外部事件。");
            var content=new UriBuilder(link){Path=link.AbsolutePath[..^5]+".xaml"};
            return DecodePage(await ReadOnlinePage(content.Uri,token),token);
        }
        if (action!="online" || input.Value<bool?>("approved")!=true)
            throw new IOException("请先确认联网主页来源。");
        var url=PageURL(input.Value<string>("url")??"");
        string cache=Under(root,"PageCache",PackageSignature(url.AbsoluteUri)+".xml");
        bool cached=File.Exists(cache);
        if (input.Value<bool>("cached")) {
            if (!cached) throw new IOException("此主页没有可用的缓存。");
            return DecodePage(ReadLocalPage(cache),token);
        }
        if (cached && !input.Value<bool>("force") && DateTime.UtcNow-File.GetLastWriteTimeUtc(cache)<TimeSpan.FromMinutes(10))
            return DecodePage(ReadLocalPage(cache),token);
        string markup=await ReadOnlinePage(url,token);
        var result=DecodePage(markup,token);
        token.ThrowIfCancellationRequested();
        LocalGameDataStore.AtomicWrite(cache,PageEncoding.GetBytes(markup),null,false);
        return result;
    }

    static object HelpCatalog(JObject input,CancellationToken token) {
        string folder=Under(Root(input),"Help");
        if (input.Value<string>("action")=="folder") {
            Directory.CreateDirectory(folder);
            return new {path=folder};
        }
        using var content=typeof(Host).Assembly.GetManifestResourceStream("PCLLF.Mac.Guides.json")
            ?? throw new IOException("帮助目录资源丢失。");
        using var reader=new StreamReader(content);
        var entries=JsonConvert.DeserializeObject<List<GuideEntry>>(reader.ReadToEnd()) ?? [];
        if (input.Value<string>("language") == "en") {
            using var dictionary = typeof(Host).Assembly.GetManifestResourceStream("PCLLF.Mac.English.json")
                ?? throw new IOException("帮助目录资源丢失。");
            using var labels = new StreamReader(dictionary);
            var translations = JsonConvert.DeserializeObject<Dictionary<string,string>>(labels.ReadToEnd()) ?? [];
            string Translate(string key) => translations.TryGetValue(key,out var value) ? value : LauncherText.Get(key,LauncherText.English);
            // Only translate the embedded cards. Keep the original keywords in
            // the search index and all URLs, IDs and route names unchanged.
            entries = entries.Select(item => item with {
                title = Translate(item.title),summary = Translate(item.summary),
                body = item.body == null ? null:Translate(item.body),
                groups = item.groups.Select(Translate).ToArray(),
                keywords = Translate(item.keywords)+" "+item.keywords+" "+item.title
            }).ToList();
        }
        var local=LoadGuideDirectory(folder,entries,token);
        entries=local.Entries;
        int bad=local.Skipped;
        string query=(input.Value<string>("query")??"").Trim();
        if (query.Length>128) throw new IOException("搜索词太长。");
        string group=input.Value<string>("group")??"";
        var filtered=entries.Where(e=>group=="" || e.groups.Contains(group));
        if (query!="") {
            var candidates=filtered.Where(e=>e.searchable).Select(e=>new GuideMatch(e)).ToList();
            filtered=LegacyBaseSearch.Search<GuideMatch,GuideToken>(candidates,query,5,.08)
                .OrderByDescending(item=>string.Equals(item.Entry.legacy,query,StringComparison.OrdinalIgnoreCase))
                .Take(60).Select(item=>item.Entry);
        }
        return new {groups=entries.SelectMany(e=>e.groups).Distinct(),entries=filtered.ToArray(),skipped=bad};
    }
}
