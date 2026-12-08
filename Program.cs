using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Principal;
using PetitPlanetFPSUnlocker.Service;
using PetitPlanetFPSUnlocker.Utility;

namespace PetitPlanetFPSUnlocker
{
    internal static class Program
    {
        private static readonly string MutexName = "7B41D2A6-3C58-4E77-A1F0-9C2B6D5E8A31";
        private static readonly string EventName = "E3A9C4F1-6B27-4D50-8C11-2F7D9A6B3E44";
        public static IServiceProvider ServiceProvider { get; private set; }

        /// <summary>
        /// 把未处理异常写进 crash.log。这作的「闪退」反馈此前什么都不留，没法定位；
        /// 有了它至少能拿到异常类型和堆栈。
        /// </summary>
        private static void InstallCrashLogging()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => WriteCrashLog(e.Exception, "UI");
            AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject as Exception, "AppDomain");
        }

        private static void WriteCrashLog(Exception? ex, string source)
        {
            try {
                string path;
                try {
                    // 先试 exe 同目录（正常情况），不可写就退到 %TEMP%
                    path = Path.Combine(AppContext.BaseDirectory, "crash.log");
                    using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                }
                catch {
                    path = Path.Combine(Path.GetTempPath(), "PetitPlanetFPSUnlocker.crash.log");
                }

                var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source} v{AppInfo.CurrentVersion}{Environment.NewLine}{ex}";
                File.AppendAllText(path, text + Environment.NewLine + Environment.NewLine);
            }
            catch {
                // 记录本身失败时不能再抛
            }
        }
        [STAThread]
        static void Main()
        {
            // 「闪退」类反馈里最需要的是留个现场：任何未处理异常都落到 crash.log
            InstallCrashLogging();

            if (File.Exists("PetitPlanet.exe"))
            {
                MessageBox.Show(
                    L10n.T("Do not place the unlocker in the game folder.", "请不要将解锁器放在游戏目录中。"),
                    L10n.T("Error", "错误"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using var mutex = new Mutex(true, MutexName, out var isFirst);

            if (!isFirst) {
                // second instance
                try {
                    using var evt = EventWaitHandle.OpenExisting(EventName);
                    evt.Set();
                }
                catch { }
                return;
            }

            using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            _ = Task.Run(() => {
                while (showEvent.WaitOne()) {

                    var form = Application.OpenForms
                        .OfType<MainForm>()
                        .FirstOrDefault();

                    if (form is { IsHandleCreated: true }) {
                        form.RestoreFromTray();
                    }

                }
            });

            if (!IsAdministrator()) {
                try {
                    ProcessStartInfo processInfo = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(processInfo);
                }
                catch {
                    // ignored
                }

                return;
            }

            var services = new ServiceCollection();
            services.AddTransient<MainForm>();
            services.AddTransient<SettingsForm>();
            services.AddTransient<SetupForm>();
            services.AddSingleton<ConfigService>();
            services.AddSingleton<GameDisplayService>();
            services.AddSingleton<MemoryService>();
            services.AddSingleton<ProcessService>();

            ServiceProvider = services.BuildServiceProvider();

            // 调试/自检用：--shot <out.png> 把主界面和设置界面渲染成图片（与屏幕状态无关）
            var cli = Environment.GetCommandLineArgs();
            var shotIndex = Array.IndexOf(cli, "--shot");
            if (shotIndex > 0 && shotIndex + 1 < cli.Length) {
                RenderShot(cli[shotIndex + 1]);
                return;
            }

            ApplicationConfiguration.Initialize();
            Application.Run(ServiceProvider.GetRequiredService<MainForm>());
        }

        // 把窗口渲染成图片：不依赖屏幕截图，窗口被全屏游戏盖住也能用
        static void RenderShot(string basePath)
        {
            // 96 DPI 下 DrawToBitmap 才是 1:1 的整窗渲染，避免高 DPI 下被裁切
            try {
                Application.SetHighDpiMode(HighDpiMode.DpiUnaware);
            }
            catch {
                // 已经被设置过就算了
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var shots = new (Form Form, string Prefix)[]
            {
                (ServiceProvider.GetRequiredService<MainForm>(), string.Empty),
                (ServiceProvider.GetRequiredService<SettingsForm>(), "settings_"),
                (new AboutForm(), "about_"),
            };

            for (int i = 0; i < shots.Length; i++) {
                var form = shots[i].Form;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(20, 20);
                form.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(250);
                Application.DoEvents();

                // 高 DPI 下 WinForms 的 DrawToBitmap 可能按 2x 出图而窗体尺寸没跟上，
                // 这里按控件实际范围把窗口撑开，保证整张界面都能截到（只影响 --shot）
                int needBottom = 0;
                CollectBottom(form, ref needBottom);
                if (needBottom + 8 > form.ClientSize.Height)
                    form.ClientSize = new Size(form.ClientSize.Width, needBottom + 8);
                Application.DoEvents();
                System.Threading.Thread.Sleep(150);

                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));

                var dir = Path.GetDirectoryName(basePath) ?? string.Empty;
                var path = i == 0 ? basePath : Path.Combine(dir, shots[i].Prefix + Path.GetFileName(basePath));
                bmp.Save(path, ImageFormat.Png);
                Console.WriteLine("shot: " + path);

                form.Close();
            }
        }

        private static void CollectBottom(Control parent, ref int maxBottom)
        {
            foreach (Control child in parent.Controls) {
                maxBottom = Math.Max(maxBottom, child.Bottom);
                CollectBottom(child, ref maxBottom);
            }
        }

        static bool IsAdministrator()        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            WindowsPrincipal principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

    }
}
