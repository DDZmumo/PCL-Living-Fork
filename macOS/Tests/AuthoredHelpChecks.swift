// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum AuthoredHelpChecks {
    static func run(_ directory:URL) throws {
        let sample = """
        <?xml version="1.0" encoding="UTF-8"?>
        <StackPanel xmlns:local="clr-namespace:PCL">
          <local:MyCard Title="指南" CanSwap="True" IsSwapped="True">
            <TextBlock>本地 &amp; 只读</TextBlock>
            <MyTextBox HintText="请输入版本" />
            <MyHint Text="提示" IsWarn="False"/>
            <CopyText Text="示例文字" Title="复制示例" />
          </local:MyCard>
          <LauncherMarkupCard><LauncherMarkupTextBox Text="1.21" IsReadOnly="True"/></LauncherMarkupCard>
        </StackPanel>
        """
        let url = directory.appendingPathComponent(UUID().uuidString+".xml")
        defer {try? FileManager.default.removeItem(at:url)}
        try Data(sample.utf8).write(to:url,options:.withoutOverwriting)
        let root = try HelpXML.read(url)
        guard root.children.count == 2,let card = root.children.first,
              card.flag("CanSwap"),card.flag("IsSwapped"),card.children.count == 4,
              card.children[0].text == "本地 & 只读",card.children[1].attributes["HintText"] == "请输入版本",
              root.children[1].children.first?.flag("IsReadOnly") == true else {
            throw WorkbenchError("帮助卡片内容与预期不符。")
        }
        for xml in [
            "<Unknown/>","<MyCard Click='run'/>","<TextBlock Text='{Binding Path}'/>",
            "<Image Source='https://example.invalid/'/>","<MyTextBox><TextBlock/></MyTextBox>",
            "<!DOCTYPE a [<!ENTITY x 'text'>]><TextBlock>&x;</TextBlock>",
            "<?xml-stylesheet href='other.xml'?><MyCard/>","<MyCard>","<MyHint IsWarn='maybe'/>",
            String(repeating:"<StackPanel>",count:13)+String(repeating:"</StackPanel>",count:13),
            "<StackPanel>"+String(repeating:"<Separator/>",count:256)+"</StackPanel>",
            "<TextBlock>"+String(repeating:"a",count:262144)+"</TextBlock>"
        ] {
            do {_ = try HelpXML.decode(Data(xml.utf8))}
            catch is WorkbenchError {continue}
            throw WorkbenchError("帮助卡片接受了不支持的内容。")
        }
        print("PASS local help XML, card aliases, hints, input, events, external content and size limits")
    }
}
