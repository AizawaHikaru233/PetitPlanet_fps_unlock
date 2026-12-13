using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PetitPlanetFPSUnlocker.Service
{
    /// <summary>
    /// 诊断日志：默认关闭，设置里勾选后把内存读写的关键事件写进 fps_diag.log。
    ///
    /// 用途是排查「切场景/进商店后帧率失效」这类本地复现不了的问题：
    ///   · 游戏把帧率写回 60 的时间点，我们多久改回来；
    ///   · 改回之后 1 秒内又被写回的次数（判断是游戏在持续写，还是它只在切场景时算一次）；
    ///   · 读写失败的 Win32 错误码（针对 issue #5 的 ERROR_ACCESS_DENIED）。
    /// </summary>
    internal static class DiagnosticLog
    {
        private const long MaxBytes = 2 * 1024 * 1024;
        private static readonly object Gate = new();
        private static string? _path;

        public static bool Enabled { get; set; }

        public static string FilePath => _path ??= ResolvePath();

        public static void Write(string message)
        {
            if (!Enabled)
                return;

            lock (Gate) {
                try {
                    var path = FilePath;
                    RotateIfNeeded(path);
                    File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
                }
                catch {
                    // 诊断不能反过来把工具搞崩
                }
            }
        }

        private static void RotateIfNeeded(string path)
        {
            try {
                if (!File.Exists(path))
                    return;
                if (new FileInfo(path).Length < MaxBytes)
                    return;

                var backup = path + ".old";
                if (File.Exists(backup))
                    File.Delete(backup);
                File.Move(path, backup);
            }
            catch {
                // 轮转失败就继续往原文件写
            }
        }

        private static string ResolvePath()
        {
            try {
                var candidate = Path.Combine(AppContext.BaseDirectory, "fps_diag.log");
                // exe 目录可能不可写（放在 Program Files 之类），先试写一次
                using (new FileStream(candidate, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                return candidate;
            }
            catch {
                return Path.Combine(Path.GetTempPath(), "PetitPlanetFPSUnlocker.diag.log");
            }
        }
    }
}
