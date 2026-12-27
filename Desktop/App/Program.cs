using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("海斗助手")]
[assembly: AssemblyProduct("海斗助手")]
[assembly: AssemblyVersion("2.0.3.0")]
[assembly: AssemblyFileVersion("2.0.3.0")]
[assembly: AssemblyInformationalVersion("2.0.3")]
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
            try { if(GetProcAddress(library,"HexReadV2")==IntPtr.Zero) return 4; }
            finally { FreeLibrary(library); }
            using (var data=new ArsenalData(Path.Combine(root,"arsenal")))
                return data.IsComplete()?0:5;
        }

        [STAThread]
        internal static int Main(string[] args)
        {
            bool check=args.Contains("--check-install");
            try
            {
                string root=AppDomain.CurrentDomain.BaseDirectory;
                Book.Load(Path.Combine(root,"assets"));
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
