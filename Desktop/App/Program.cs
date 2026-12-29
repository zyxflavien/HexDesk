using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("海斗助手")]
[assembly: AssemblyProduct("海斗助手")]
[assembly: AssemblyVersion("2.1.13.0")]
[assembly: AssemblyFileVersion("2.1.13.0")]
[assembly: AssemblyInformationalVersion("2.1.13")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]

namespace HexDesk
{
    internal static class Program
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr library,string procedure);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr library);

        private static int CheckInstall(string root)
        {
            if (Book.Heroes.Count==0 || Book.Augments.Count==0) return 2;
            if (!File.Exists(Application.ExecutablePath+".config") || !File.Exists(Path.Combine(root,"README.md"))) return 3;
            // Resolve the native entry point without initializing D3D, OCR or a capture session.
            const uint DllDirectory=0x100, SystemDirectory=0x800;
            IntPtr library=LoadLibraryEx(Path.Combine(root,"HexCapture.dll"),IntPtr.Zero,DllDirectory|SystemDirectory);
            if(library==IntPtr.Zero) return 4;
            try { if(GetProcAddress(library,"HexReadV2")==IntPtr.Zero || GetProcAddress(library,"HexBorderMode")==IntPtr.Zero) return 4; }
            finally { FreeLibrary(library); }
            foreach(string tier in new[]{"all","high"})
            {
                RankData.Select(tier);
                if (!RankData.Source.IsComplete()) return 5;
            }
            return CheckUpdater(Path.Combine(root,"updater"))?0:6;
        }

        private static bool CheckUpdater(string root)
        {
            if (!AkStore.VerifyUpdater(root)) return false;
            var manifest=Path.Combine(root,"catalog.json");
            if (new FileInfo(manifest).Length>65536) return false;
            var expected=new System.Web.Script.Serialization.JavaScriptSerializer()
                .Deserialize<System.Collections.Generic.Dictionary<string,string>>(File.ReadAllText(manifest));
            var names=new[]{"augments.json","items.json","champion-riot.json","item-riot.json"}
                .Concat(Enumerable.Range(0,6).Select(i=>"champion"+i+".png"))
                .Concat(Enumerable.Range(0,9).Select(i=>"item"+i+".png")).ToArray();
            if (expected==null || expected.Count!=names.Length) return false;
            using(var sha=System.Security.Cryptography.SHA256.Create())
            foreach(string name in names)
            using(var file=File.OpenRead(Path.Combine(root,"catalog",name)))
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-",""),expected[name],
                    StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        [STAThread]
        internal static int Main(string[] args)
        {
            bool check=args.Contains("--check-install");
            try
            {
                string root=AppDomain.CurrentDomain.BaseDirectory;
                AkStore.Initialize(root,check);
                RankData.Open(check);
                if (check) return CheckInstall(root);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                UseDisplayScale();
                using (var desk=new Desk())
                {
                    string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string settings=string.IsNullOrEmpty(local)?null:Path.Combine(local,"HexDesk");
                    desk.AttachLog(settings);
                    desk.AttachAutomatic(settings);
                    Application.Run(desk);
                }
                return 0;
            }
            catch(Exception e)
            {
                if (!check) MessageBox.Show("启动失败，请确认已完整解压程序、离线资源及捕获组件。\n"+e.Message,"海斗助手",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
        internal static void UseDisplayScale()
        {
            using (var probe=new Control())
            using (var g=probe.CreateGraphics())
            {
                var screen=Screen.PrimaryScreen.WorkingArea;
                Ink.Scale=Math.Max(.75f,Math.Min(g.DpiX/96f,Math.Min((screen.Width-48)/950f,(screen.Height-100)/638f)));
            }
        }
    }
}
