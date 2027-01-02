// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using PCLCS.Applications;
using MeloongCore.Wpf;

namespace PCL;

internal static class AboutLicenses
{
    internal static string Read(string name)
    {
        using var stream = Open(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Stream Open(string name) => AboutResources.Open("Licenses/" + name);

    internal static void WriteTransformerSource(Stream output) => TransformerSourceArchive.Write(output, Open);

    internal static void SaveTransformerSource()
    {
        try
        {
            using var source = new MemoryStream();
            WriteTransformerSource(source);
            var path = Dialogs.SaveFile("保存组件对应源码", TransformerSourceArchive.FileName,
                filter: new[] { ("zip", "ZIP 压缩文件") });
            if (path is null) return;
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            source.Position = 0;
            source.CopyTo(file);
            ModMain.Hint("已保存 Transformer Discovery Service 对应源码。", ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint("保存组件对应源码失败：" + error.Message, ModMain.HintType.Red); }
    }
}
