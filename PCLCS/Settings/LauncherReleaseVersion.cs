// SPDX-License-Identifier: MPL-2.0
// The numeric and prerelease ordering used by LF ModLauncherUpdate, without a UI dependency.
using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace PCLCS;

public static class LauncherReleaseVersion {
    public static bool TryParse(string? text,out Version core,out string preview) {
        core=new Version(0,0,0,0);
        preview="";
        if (text==null || text.Length>96) return false;
        var match=Regex.Match(text,@"\A[vV]?([0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)(?:-([0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*))?\z");
        if (!match.Success || !Version.TryParse(match.Groups[1].Value,out var value)) return false;
        core=new Version(value.Major,value.Minor,Math.Max(0,value.Build),Math.Max(0,value.Revision));
        preview=match.Groups[2].Value;
        return true;
    }
    public static int Compare(string left,string right) {
        if (!TryParse(left,out var a,out var ap) || !TryParse(right,out var b,out var bp))
            throw new ArgumentException("发布版本号无效。");
        int order=a.CompareTo(b);
        if (order!=0) return order;
        if (ap=="" || bp=="") return ap==bp ? 0:ap=="" ? 1:-1;
        static string[] Terms(string text) => Regex.Matches(text.ToLowerInvariant(),"[0-9]+|[a-z]+")
            .Cast<Match>().Select(m=>m.Value).ToArray();
        string[] x=Terms(ap),y=Terms(bp);
        for (int i=0;i<Math.Min(x.Length,y.Length);i++) {
            bool ax=char.IsDigit(x[i][0]),by=char.IsDigit(y[i][0]);
            if (ax!=by) return ax ? -1:1;
            string l=x[i],r=y[i];
            if (ax) {
                l=l.TrimStart('0'); r=r.TrimStart('0');
                if (l.Length!=r.Length) return l.Length.CompareTo(r.Length);
            }
            order=string.CompareOrdinal(l,r);
            if (order!=0) return order;
        }
        return x.Length.CompareTo(y.Length);
    }
}
