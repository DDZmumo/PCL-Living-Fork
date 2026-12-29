// SPDX-License-Identifier: MPL-2.0
using System.Net;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed class GuideImages : HttpMessageHandler {
        internal int Requests;
        internal string Mode="ok";
        internal readonly byte[] Sample=Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            Requests++;
            Require(request.Headers.Authorization==null && !request.Headers.Contains("x-api-key") &&
                    !request.Headers.Contains("Cookie"),"page image credential disclosure");
            var response=new HttpResponseMessage(Mode=="redirect" ? HttpStatusCode.Redirect:HttpStatusCode.OK) {
                Content=new ByteArrayContent(Mode=="empty" ? []:Sample)
            };
            if (Mode=="redirect") response.Headers.Location=new Uri("https://localhost/");
            response.Content.Headers.ContentType=new(Mode=="html" ? "text/html":"image/png");
            if (Mode=="large") response.Content.Headers.ContentLength=8<<20;
            return Task.FromResult(response);
        }
    }
    private static async Task CheckPageImages() {
        Require(PageURL("https://pclhomeplazaoss.lingyunawa.top:26994/d/Homepages/Test/Custom.xaml").Port==26994 &&
                !IsHomeGallery("pclhomeplazaoss.lingyunawa.top.example.org",26994) &&
                !IsHomeGallery("pclhomeplazaoss.lingyunawa.top",26995),"upstream gallery host and port");
        var mock=new GuideImages();
        using var http=new HttpClient(mock);
        const string source="https://images.example.org/page.png";
        foreach (var rejected in new[]{"http://foo.example.org/image.png","https://localhost/a.png",
                    "https://192.168.1.10/a.png","https://images.example.org:8443/a.png"}) {
            try {await PageImage(rejected,http,default);throw new Exception("accepted private page asset");}
            catch (Exception e) when (e is IOException or ArgumentException) { }
        }
        Require(mock.Requests==0,"untrusted input issued a request");
        Require((await PageImage(source,http,default)).SequenceEqual(mock.Sample),"image bytes changed");
        foreach (string mode in new[]{"html","redirect","large","empty"}) {
            mock.Mode=mode;
            try {await PageImage(source,http,default);throw new Exception("accepted invalid page content");}
            catch (Exception error) when (error is IOException or HttpRequestException) { }
        }
        Console.WriteLine("PASS remote page image opt-in transport, MIME, size, redirect and private host refusal");
    }
}
