#!/usr/bin/env python3
# macOS compatibility layer for PCL Living Fork 1.8.3.
# Reads original sources without rewriting them. Upstream LICENCE and NOTICE.md apply.
import sys, re, json, shutil, colorsys, hashlib, pathlib, xml.etree.ElementTree as ET
P = pathlib.Path
root = P(__file__).resolve().parents[2]
target = P(sys.argv[1])
main = root / "classic/modern/Main"
base = root / "classic/presentation"
inputs = {}
def read(file):
    data = file.read_bytes()
    inputs[str(file.relative_to(root))] = hashlib.sha256(data).hexdigest()
    return data.decode('utf-8-sig')
def text(value):
    match = re.fullmatch(r"\{lang:Tr '(.*)'\}",value)
    return match.group(1) if match else value
def tag(s): return s.split("}")[-1]
def materialize(node):
    item = {tag(k):text(v) for k,v in node.attrib.items() if not k.startswith("{http://schemas.microsoft.com/expression/")}
    item["Kind"] = tag(node.tag)
    return item
def page(file):
    tree=ET.fromstring(read(file))
    result=[materialize(el) for el in tree.iter() if el is tree or el.attrib]
    return result
def match(pattern,s): return re.search(pattern,s,re.S).group(1)
pages = {}
for file in [main/'FormMain.xaml',*sorted((main/'Pages').rglob('*.xaml')),
             *sorted((base/'Controls').glob('*.xaml')), *sorted((main/'Controls/MyMsg').glob('*.xaml'))]:
    if file.stem in pages: raise RuntimeError('Duplicate XAML '+file.stem)
    pages[file.stem] = page(file)
def find(name,page='FormMain'):
    return next(r for r in pages[page] if r.get('Name') == name)
icons = {}
panel = read(main/'Accounts/ClassicAccountPanel.cs')
options = read(main/'Pages/PageLaunch/ClassicLaunchOptions.cs')
for code in [read(root/'PCLCS/Foundation/LegacyBaseIcons.cs'),panel,options,read(main/'Accounts/ClassicAccountsPage.cs')]:
    icons.update(re.findall(r'const (?:global::System.String|string) (\w+)\s*=\s*"((?:F[01]\s*)?[Mm][^"]+)"',code))
for k in ['IconButtonTheme','IconButtonLikeLine','IconButtonServer','IconButtonEdit','PlusLogo','PersonLogo','WardrobeLogo','SwitchLogo']:
    assert k in icons, 'Upstream icon missing '+k
# Runtime assignments from FormMain.xaml.cs and ClassicAccountPanel.cs.
formCode=read(main/'FormMain.xaml.cs')
assert 'BtnTitleSelect5.Logo = ModBase.Logo.IconButtonLikeLine;' in formCode
find('BtnTitleSelect5')['Logo'] = icons['IconButtonLikeLine']
find('BtnTitleTheme')['Logo'] = icons['IconButtonTheme']
# Runtime-created rows are described by the original C# views.
xamlCount=len(pages)
tools=read(main/'ClassicTools.cs')
logs=read(main/'Pages/PageOther/ClassicLogsPage.cs')
accountCode=read(main/'Accounts/ClassicAccountsPage.cs')
def row(key,title,logo='',scale=1,height=36):
    return {'Kind':'MyListItem','Name':key,'Title':title,'Logo':logo,'LogoScale':str(scale),'Height':str(height)}
def heading(title):
    return {'Kind':'TextBlock','Text':title}
def runtimeSide():
    result=[]
    for line in accountCode.splitlines():
        if 'list.Children.Add(Caption(' in line:
            result.append(heading(match(r'Get\("([^"]+)"',line)))
        m=re.search(r'NavItem\(Section\.(\w+), "([^"]+)", ([^,]+), ([.0-9]+)\)',line)
        if not m: continue
        key,title,ref,scale=m.groups()
        icon=find(ref.split('.')[1],'PageLaunchLeft')['Logo'] if ref.startswith('_source.') else icons[ref.split('.')[-1]]
        result.append(row(key,title,icon,scale))
    assert [i.get('Name') for i in result if 'Name' in i]==['Microsoft','Offline','External','Skins','Capes']
    return result
pages['ClassicAccounts']=runtimeSide()
navSource=read(main/'Pages/PageDownload/PageDownloadLeft.xaml.cs')
header=match(r'label.Text = LauncherText.Get\("([^"]+)"',navSource)
pages['ClassicFavorites']=[heading(header)]+[r for r in pages['PageDownloadLeft'] if r['Kind']=='MyListItem' and r.get('Name')!='ItemInstall']
items=re.findall(r'\bAdd\("([^"]+)",',tools)
headers=re.findall(r'Caption\("([^"]+)"',tools)
assert items[:5]==['LivingAgent','投影管理','种子探索器','账号与皮肤库','日志']
pages['ClassicOther']=[
    heading(headers[0]),row('ItemAgent',items[0],match(r'Add\("LivingAgent", "([^"]+)"',tools),.83),
    row('ItemSchematic',items[1],icons['IconButtonOpen'],.76),
    row('ItemExplorer',items[2],match(r'MapGlyph = "([^"]+)"',tools),.81),
    row('ItemAccounts',items[3],icons['IconButtonEdit'],.78),
    find('ItemTest','PageOtherLeft'),heading(headers[1]),find('ItemHelp','PageOtherLeft'),
    row('ItemLogs',items[4],match(r'Glyph = "([^"]+)"',logs),.86),find('ItemAbout','PageOtherLeft')]
selectCode=read(main/'Pages/PageSelectLeft.xaml.cs')
selection=re.findall(r'Title = (?:LauncherText.Get\()?"([^"]+)"\)?,\s+Height = 34d,.*?Logo = "([^"]+)"',selectCode,re.S)
assert len(selection)==3
pages['FolderActions']=[row(key,title,logo,.84,34) for key,(title,logo) in zip(['Create','Add','Pack'],selection)]
# Resolve static properties and the assignments performed by the WPF constructors.
instance=read(main/'Pages/PageInstance/PageInstanceLeft.xaml.cs')
java=read(main/'Pages/PageSetup/PageSetupJava.cs')
icons['IconButtonHelp']=find('ItemHelp','PageOtherLeft')['Logo']
icons['IconButtonPersonalSettings']=match(r'IconButtonPersonalSettings = "([^"]+)"',read(root/'modern/Main/Modules/Base/ModBase.cs'))
icons['PageSetupJava.Icon']=match(r'const string Icon = "([^"]+)"',java)
# Newer branches declare the per-instance login icon outside the classic UI.
if any(el.get('Logo') == '{x:Static local:PageInstanceLogin.Icon}' for el in pages['PageInstanceLeft']):
    login=read(root/'modern/Main/Application/PageInstanceLogin.cs')
    icons['PageInstanceLogin.Icon']=match(r'const string Icon = "([^"]+)"',login)
for name in ['Copy','History']:
    icons['InstanceSidebarIcons.'+name]=match('const string '+name+r' = "([^"]+)"',instance)
for name in ['Keyboard','Export']:
    original=match('string '+name+r' = Outline\((.*?)\);',instance)
    icons['InstanceSidebarIcons.'+name]='Outline2 '+' '.join(re.findall(r'"([^"]+)"',original))
for name,source in [('PageInstanceLeft',instance),('PageSetupLeft',read(main/'Pages/PageSetup/PageSetupLeft.xaml.cs'))]:
    for el in pages[name]:
        ref=re.fullmatch(r'\{x:Static local:([^}]+)\}',el.get('Logo',''))
        if ref: el['Logo']=icons[ref.group(1)]
    for item,value in re.findall(r'(Item\w+)\.Logo = (?:ModBase\.Logo|LegacyBaseIcons)\.(\w+);',source):
        if item!='ItemModify': find(item,name)['Logo']=icons[value]
settings = read(root/'PCLCS/Settings/LegacySettingsDefinitions.cs')
defs={k:int(v) for k,v in re.findall(r'Add\("(\w+)", (\d+)[,)]',settings)}
consts=read(main/'Modules/ModSecret.cs')
defs.update({k:int(v) for k,v in re.findall(r'Int32 (Default\w+) = (\d+);',consts)})
appearance=read(base/'Window/LegacyMainWindowAppearance.cs')
logo=match(r'view\.LabTitleLogo\(\)\.Text = logoType == 1 \? "([^"]+)"',appearance)
launch=read(base/'Launch/LegacyLaunchLeft.cs')
buttons={}
for line in launch.splitlines():
    m=re.search(r'case (\d+):.*GlobalButtons\.Text\(PCLCS\.LauncherText\.Get\("([^"]+)"',line)
    if m:
        detail=re.search(r'VersionText\(PCLCS\.LauncherText\.Get\("([^"]+)"',line)
        buttons[m.group(1)]=[m.group(2),detail.group(1) if detail else '']
assert set(buttons)=={'0','1','2','3'}
accountButtons=dict(re.findall(r'AccountMethod\.(\w+) => \("([^"]+)"',panel))
accountButtons['External']=match(r'_ => \("([^"]+)"',panel)
assert accountButtons['Offline']=='添加离线账号'
theme=read(root/'presentation/Foundation/LegacyThemeService.cs')
curve=read(root/'presentation/Foundation/LegacyColor.cs')
centers=[float(n.strip()) for n in match(r'double\[\] centers = \{([^}]+)\}',curve).split(',')]
def hsl(h,s,l):
    f=(h%360)/30; j=int(f)
    center=50-((1-f+j)*centers[j]+(f-j)*centers[j+1])*s
    lev=0.5*(l/center if l<center else 1+(l-center)/(100-center))
    return '#'+''.join('%02X'%round(c*255) for c in colorsys.hls_to_rgb(h/360,lev,s/100))
roles={name:(a,b) for name,a,b in re.findall(r'\{"([^"]+)",new\[\]\{"(#[0-9A-F]+)","(#[0-9A-F]+)"\}\}',theme)}
grays = [re.findall('#[0-9A-F]+',part) for part in re.findall(r'new\[\]\{([^\n]*?)\}',match(r'string\[\] grays=dark(.*?);',theme))]
tones = re.findall('#[0-9A-F]+',match(r'string\[\] tones=\{([^}]+)',theme))
h,s,d,l = defs['DefaultThemeHue'],defs['DefaultThemeSat'],defs['DefaultThemeDelta']-90,defs['DefaultThemeLight']-20
palettes={}
for dark in (True,False):
    colors = {k:v[int(dark)] for k,v in roles.items()}
    lightColors=[hsl(h,s*.2,25+l*.3)]+[hsl(h,s,b+l) for b in [45,55,65]]+[hsl(h,s,b) for b in (80+l*.4,91+l*.1,95,97)]
    for i in range(8):
        colors[str(i+1)]=(tones if dark else lightColors)[i]
        colors['Gray'+str(i+1)]=grays[0 if dark else 1][i]
    for index,delta in enumerate([-1,0,1]):
        colors['Title'+str(index)]=hsl(h+delta*d*(0.5 if dark else 1),72 if dark else s,
                         (20 if delta else 24) if dark else ((48 if delta else 54)+l))
        colors['Back'+str(index)]=hsl(h+delta*15,15 if dark else s*.8,(11 if delta else 14) if dark else 91)
    palettes['dark' if dark else 'light']=colors
frost=read(base/'Controls/ClassicFrost.cs')
defs['sidebarTint']=float(match(r'SidebarTintOpacity = ([0-9.]+)',frost))
defs['cardTint']=float(match(r'CardTintOpacity = ([0-9.]+)',frost))
defs['headSize']=int(match(r'_head = new\(\) \{ Width = (\d+)',panel))
defs['avatarSize']=int(match(r'_avatar = new\(\) \{ Width = (\d+)',panel))
defs['displayNameSize']=int(match(r'_name = new\(\) \{ FontSize = (\d+)',panel))
defs['accountActionWidth']=int(match(r'_primary = new\(\) \{ Height = \d+, MinWidth = (\d+)',panel))
defs['accountActionHeight']=int(match(r'_primary = new\(\) \{ Height = (\d+)',panel))
# Keep the poster's paths, dimensions, labels and timings with their original source.
splash=read(main/'ClassicStartupSplash.cs')
farewell=read(main/'ClassicFarewell.cs')
figure=read(root/'modern/Main/Glass/WindowFigure.cs')
motion=read(root/'modern/Main/Glass/WindowMotion.cs')
assert '(folders ? .25 : 0) + (selection ? .5 : 0) + (workspace ? .25 : 0)' in motion
for name,source,keys in [('Splash',splash,['MaxSeconds','FillSeconds','FillDelay','RevealSpread','RevealGrow','BurstLead']),('Farewell',farewell,['Spread','Grow'])]:
    for key in keys: defs[name+key]=float(match(r'\b'+key+r' = ([.0-9]+)',source))
defs['SplashLogoSize']=int(match(r'_logo = new\(\) \{ Width = (\d+)',splash))
defs['SplashMajor']=int(match(r'int major = classic \? (\d+)',figure))
defs['SplashMinor']=int(match(r'Append\(fraction, classic \? (\d+)',figure))
defs['SplashUnit']=int(match(r'Append\(unit, classic \? (\d+)',figure))
pages['ClassicStartupSplash']=[dict(Name=key, Text=match(pattern,splash)) for key,pattern in [
    ('Name',r'_name = new\(\) \{ Text = "([^"]+)"'),('Loading',r'var label = new TextBlock \{ Text = "([^"]+)"'),
    ('Folder',r'Get\("(正在查找游戏文件夹)"'),('Instance',r'Get\("(正在读取本地游戏实例)"'),('Ready',r'Get\("(正在进入主界面)"')]]
icons['PCLLF.Logo']=match(r'Figures="([^"]+)"',read(root/'modern/Main/Images/Branding/PCLLF.Logo.xaml'))
# Index both shells at the same upstream revision. The rail, buttons,
# icon paths and dimensions are taken directly from the LF workbench.
glass=root/'modern/Main/Glass'
glass_xml=glass/'GlassLauncherView.xaml'
pages['GlassLauncherView']=page(glass_xml)
shell=ET.fromstring(read(glass_xml))
for node in shell.iter():
    attrs=materialize(node)
    if attrs.get('Key')=='WorkspaceNavRowHeight':defs['GlassNavRowHeight']=float(node.text)
    if attrs['Kind']=='Geometry' and attrs.get('Key','').startswith('Icon'):
        key='Glass'+attrs['Key'][4:]
        icons[key]='Outline2 '+node.text
        if key=='GlassPlay':icons['GlassPlayFilled']=node.text
    if attrs.get('Name')=='NavLink':
        icons['GlassLink']='Outline2 '+next(el.attrib['Data'] for el in node.iter() if tag(el.tag)=='Path')
    if attrs.get('Name')=='WorkspaceGrid':
        defs['GlassRailGap']=float(next(el for el in node.iter() if tag(el.tag)=='ColumnDefinition' and el.get('Width','').isdigit()).get('Width'))
controller=read(glass/'GlassLauncherView.xaml.cs')
for name in ('RailCollapsedWidth','RailExpandedWidth','CompactWorkspaceWidth','StandardWorkspaceWidth'):
    defs['Glass'+name]=float(match(r'\b'+name+r'\s*=\s*(\d+)',controller))
columns=re.search(r'SecondaryWidth\(bool wide\) => wide \? (\d+) \+ (\d+) \* WorkspaceWidthProgress : (\d+) \+ (\d+)',controller)
for key,num in zip(('HomeBase','HomeExtra','PageBase','PageExtra'),columns.groups()): defs['Glass'+key]=float(num)
for name,path in re.findall(r'const string (\w+) = "([^"]+)"',read(glass/'GlassSidebarIcons.cs')):
    icons['GlassSide'+name]=path
for original in ('GlassLauncherView.Identity.cs','GlassLauncherView.AccountCard.cs','GlassSettingsSidebar.cs','GlassPersonalizationPage.cs',
                 'ShellStyleThumbnail.cs','GlassLauncherViewState.cs','GlassPageLayout.cs','GlassTheme.cs','GlassSidebarPalette.cs','GlassCommandChrome.cs'):
    read(glass/original)
for name in ('LauncherSkinAvatars','LauncherSkinSessions','LauncherSkinLoaders','LauncherAppearanceSettings'):
    read(root/'modern/Main/Application'/(name+'.cs'))
assert [e['Text'] for e in pages['GlassLauncherView'] if e.get('Name') in
        ('NavLaunchText','NavDownloadText','NavFavoritesText','NavLinkText','NavSettingsText','NavOtherText')]==['启动','下载','收藏','联机','设置','更多']
assert all('Glass'+k in icons for k in ('Play','Download','Heart','Link','Settings','More','Grid','ThemeMoon','ThemeSun','Close'))
layout={"pages":pages,"icons":icons,"settings":defs,"logo":logo,"buttons":buttons,"accounts":accountButtons,"colors":palettes}
assert [r['Text'] for r in pages['FormMain'] if r.get('Name','').startswith('BtnTitleSelect')] == ['启动','下载','收藏','联机','设置','更多']
assert find('PanTitle')['Height']=='48' and pages['PageLaunchLeft'][0]['Width']=='300'
assert logo=='PCL-LF' and defs['UiLauncherColorMode']==1
target.mkdir(exist_ok=True,parents=True)
for name in ['Branding/DefaultBackground.png','Branding/DefaultBackgroundNight.png','Branding/PCLLF.png','Branding/PCLLF.svg','Branding/LivingPCL-256.png',
             'Blocks/Grass.png','Blocks/CobbleStone.png','Blocks/Fabric.png','Blocks/NeoForge.png','Blocks/Anvil.png',
             'Blocks/CommandBlock.png','Blocks/GoldBlock.png','Blocks/GrassPath.png','Blocks/OptiFabric.png','Blocks/RedstoneBlock.png',
             'ReleaseTypes/Alpha.png','ReleaseTypes/Beta.png','ReleaseTypes/Release.png','Icons/Disabled.png','Icons/NoIcon.png',
             'Blocks/Egg.png','Blocks/RedstoneLampOn.png','Blocks/RedstoneLampOff.png',
             'Heads/00ll00.png','Heads/ChongQing.png','Heads/EasyTier.png','Heads/Hao_Tian.jpg','Heads/HerobrineXia.png',
             'Heads/Logo.png','Heads/MCBBS.png','Heads/Patrick.png','Heads/bangbang93.png','Heads/wiki.png','Heads/z0z0r4.png',
             'Heads/LTCat.jpg','Heads/DDZmumo.png','Heads/PCL2.png','Skins/Steve.png']:
    original=root/'modern/Main/Images'/name
    dest=target/'Images'/name; dest.parent.mkdir(exist_ok=True,parents=True)
    shutil.copyfile(original,dest)
    inputs[str(original.relative_to(root))]=hashlib.sha256(original.read_bytes()).hexdigest()
credit=root/'macOS/Assets/Pumivicteap.jpeg'
shutil.copyfile(credit,target/'Images/Heads/Pumivicteap.jpeg')
inputs[str(credit.relative_to(root))]=hashlib.sha256(credit.read_bytes()).hexdigest()
for filename,doc in [('Classic.json',layout),('ClassicSources.json',inputs)]:
    (target/filename).write_text(json.dumps(doc,ensure_ascii=False,separators=(',',':'),sort_keys=True),encoding='utf8')
print('Original Classic + Glass markup:',xamlCount+1,'XAML files,',len(icons),'icon geometries,',len(inputs),'indexed inputs')


# Parse just the inert, readable parts of the pinned Help.zip. No downloaded XAML is executed.
import zipfile
archive=root/'Plain Craft Launcher 2/Resources/Help.zip'
raw=archive.read_bytes()
assert hashlib.sha1(b'blob '+str(len(raw)).encode()+b'\0'+raw).hexdigest()=='432fd752fb313e181e8bea0d96b1058f644dedc0'
inputs[str(archive.relative_to(root))]=hashlib.sha256(raw).hexdigest()
topics=[]
def helpLine(node):
    value=materialize(node)
    body=value.get('Text') or value.get('Title') or value.get('Content') or ''.join(node.itertext()).strip()
    return {'kind':tag(node.tag),'text':body,'info':value.get('Info',''),'warning':value.get('IsWarn')=='True',
            'event':value.get('EventType',''),'target':value.get('EventData') or value.get('Source','')}
with zipfile.ZipFile(archive) as z:
    for f in sorted(z.namelist()):
        if not f.endswith('.json'):continue
        info=json.loads(z.read(f).decode('utf-8-sig'))
        xaml=f[:-5]+'.xaml'
        groups=[]
        if xaml in z.namelist():
            tree=ET.fromstring('<Help xmlns:x="x" xmlns:local="local">'+z.read(xaml).decode('utf-8-sig')+'</Help>')
            for el in tree.iter():
                kind=tag(el.tag)
                if kind=='MyCard':
                    groups.append(dict(title=el.get('Title',''),expanded=el.get('IsSwapped')!='True',lines=[]))
                if kind in ('TextBlock','MyHint','Label','MyListItem','MyButton','MyTextButton','MyIconTextButton','MyImage'):
                    line=helpLine(el)
                    if not line['text'] and kind!='MyImage':continue
                    if not groups:groups.append(dict(title='',expanded=True,lines=[]))
                    groups[-1]['lines'].append(line)
        topics.append(dict(id=f,title=info['Title'],description=info.get('Description',''),keywords=info.get('Keywords',''),
                           tags=info.get('Types',[]),author=info.get('__Author__',''),event=info.get('EventType',''),
                           target=info.get('EventData',''),groups=groups))
assert len(topics)==40
(target/'Help.json').write_text(json.dumps(topics,ensure_ascii=False,separators=(',',':')),encoding='utf8')
(target/'ClassicSources.json').write_text(json.dumps(inputs,sort_keys=True,separators=(',',':')),encoding='utf8')
print('Original PCL help:',len(topics),'topics')
