// Entry identity and product metadata retained from the LF WPF application.
#if HAS_MODERN
extern alias modern;
using Primary = modern::PCL.ModernShellFactory;
#elif HAS_CLASSIC
extern alias classic;
using Primary = classic::PCL.ClassicShellFactory;
#endif
using System.Reflection;
using System.Resources;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("PCL Living Fork")]
[assembly: AssemblyDescription("基于 PCL 原项目的第三方修改版本")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyProduct("PCL Living Fork")]
[assembly: AssemblyCopyright("Copyright © 成都瓜皮龙科技有限公司")]
[assembly: AssemblyConfiguration("PCL-Living-Fork")]
[assembly: SupportedOSPlatform("Windows7.0")]
[assembly: ComVisible(false)]
[assembly: Guid("fc6bb5fb-fe5c-4b25-84d7-2effb821c4bd")]
[assembly: AssemblyVersion("1.8.4.0")]
[assembly: AssemblyFileVersion("1.8.4.0")]
[assembly: AssemblyInformationalVersion(Primary.ProductVersion)]
[assembly: NeutralResourcesLanguage("")]
