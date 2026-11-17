using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace _3DLaserGlueInspection
{
    /// <summary>
    /// 在软件运行期间每天检查图片所在磁盘，超过 80% 时按日期从旧到新删除所有产品的历史图片目录。
    /// 每分钟读取已保存的产品设置，合并同一磁盘的保存根目录；保留当天及未来日期、非日期目录和目录链接。
    /// </summary>
    /// <remarks>
    /// 实例拥有后台计时器，主窗口关闭时必须 Dispose；不访问 UI，不持有产品模型或图像资源。
    /// 通过互斥标志避免计时器重入，执行日期写入独立状态文件以避免重启后当天重复清理。
    /// Dispose 只请求停止，不等待正在进行的单个目录删除，下一目录操作前会检查停止状态。
    /// </remarks>
    internal sealed class ImageCleanupService : IDisposable
    {
        /// <summary>触发清理的已用空间比例；一旦开始清理，必须低于此值才停止。</summary>
        private const double UsageLimit = 0.8;
        /// <summary>返回当前产品 OtherSet.xml 路径快照的回调，在工作线程执行。</summary>
        private readonly Func<IEnumerable<string>> getConfigFiles;
        /// <summary>记录中文运行信息的回调；第二个参数表示是否为警告。</summary>
        private readonly Action<string, bool> writeLog;
        /// <summary>每日执行状态的绝对文件路径，不属于图片数据目录。</summary>
        private readonly string statePath;
        /// <summary>各保存根目录最近执行的本地日期，仅由获得运行标志的线程访问。</summary>
        private readonly Dictionary<string, DateTime> lastRunDates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        /// <summary>负责每分钟唤醒的后台计时器，由当前实例释放。</summary>
        private readonly Timer timer;
        /// <summary>是否已经成功读取持久化状态；读取失败时本轮不删除图片。</summary>
        private bool stateLoaded;
        /// <summary>计时器回调运行标志，通过 Interlocked 更新。</summary>
        private int running;
        /// <summary>关闭请求标志，通过 Interlocked 写入、Volatile 读取。</summary>
        private int disposed;

        /// <summary>创建后台清理服务，立即检查一次，此后每分钟重新读取配置和检查每日计划。</summary>
        /// <param name="getConfigFiles">非空回调，返回已保存的当前产品配置路径；返回空集合表示没有可用产品。</param>
        /// <param name="writeLog">非空日志回调，须支持工作线程调用且不得同步等待 UI。</param>
        /// <param name="statePath">非空执行状态文件路径；其父目录会按需创建，调用方须保证可写。</param>
        /// <exception cref="ArgumentNullException">配置回调、日志回调或状态路径为空。</exception>
        /// <remarks>构造不读取产品文件；后台异常被记录，线程池线程不会因普通文件错误退出应用。</remarks>
        internal ImageCleanupService(Func<IEnumerable<string>> getConfigFiles, Action<string, bool> writeLog, string statePath)
        {
            this.getConfigFiles = getConfigFiles ?? throw new ArgumentNullException(nameof(getConfigFiles));
            this.writeLog = writeLog ?? throw new ArgumentNullException(nameof(writeLog));
            this.statePath = Path.GetFullPath(statePath ?? throw new ArgumentNullException(nameof(statePath)));
            timer = new Timer(CheckSchedules, null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        }

        /// <summary>在后台线程串行检查计划；读取、删除和日志错误均限制在此服务内并保留异常信息。</summary>
        /// <param name="state">计时器传入的状态对象；本服务不使用。</param>
        /// <remarks>重叠回调直接退出；关闭后不启动新轮次，不获取或阻塞 UI 线程。</remarks>
        private void CheckSchedules(object state)
        {
            if (Volatile.Read(ref disposed) != 0 || Interlocked.CompareExchange(ref running, 1, 0) != 0)
                return;
            try
            {
                RunScheduledCleanup(DateTime.Now);
            }
            catch (Exception ex)
            {
                Log("后台检查失败：" + ex, true);
            }
            finally
            {
                Volatile.Write(ref running, 0);
            }
        }

        /// <summary>读取各产品的清理时间，按保存路径去重，将当天到期的计划按磁盘合并执行。</summary>
        /// <param name="now">本轮检查的本地时间；启动或休眠恢复后会补做当天已经到期而尚未执行的计划。</param>
        /// <remarks>仅由持有运行标志的计时器线程调用。先保存执行日期再删除，失败后不在同一天反复尝试。</remarks>
        private void RunScheduledCleanup(DateTime now)
        {
            if (!stateLoaded)
            {
                if (File.Exists(statePath))
                {
                    foreach (XElement entry in XDocument.Load(statePath).Root.Elements("Root"))
                        lastRunDates[(string)entry.Attribute("path")] = DateTime.ParseExact(
                            (string)entry.Attribute("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                stateLoaded = true;
            }

            var schedules = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
            foreach (string configFile in getConfigFiles())
            {
                try
                {
                    XElement settings = XDocument.Load(configFile).Root;
                    string root = NormalizeImageRoot((string)settings.Element("SaveImagePath"));
                    int hour = (int?)settings.Element("ImageCleanupHour") ?? 18;
                    int minute = (int?)settings.Element("ImageCleanupMinute") ?? 30;
                    if (hour < 0 || hour > 23 || minute < 0 || minute > 59)
                        throw new InvalidDataException("清理时间必须为有效的 24 小时时间。");
                    TimeSpan time = new TimeSpan(hour, minute, 0);
                    // 多个产品共享路径时采用最早的时间，每个保存路径一天只触发一次。
                    if (!schedules.ContainsKey(root) || time < schedules[root])
                        schedules[root] = time;
                }
                catch (Exception ex)
                {
                    Log("无法读取图片清理配置 " + configFile + "：" + ex.Message, true);
                }
            }

            var due = schedules.Where(item => IsDue(now, item.Value,
                lastRunDates.TryGetValue(item.Key, out DateTime lastRun) ? lastRun : DateTime.MinValue)).ToArray();
            foreach (var volume in due.GroupBy(item => Path.GetPathRoot(item.Key), StringComparer.OrdinalIgnoreCase))
            {
                if (Volatile.Read(ref disposed) != 0)
                    return;
                foreach (var schedule in volume)
                    lastRunDates[schedule.Key] = now.Date;
                SaveRunDates();

                string[] roots = schedules.Keys.Where(root => string.Equals(Path.GetPathRoot(root), volume.Key,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
                try
                {
                    Log("开始检查磁盘 " + volume.Key + "，保存路径：" + string.Join("；", roots), false);
                    CleanupDisk(roots, () => GetDiskUsage(volume.Key), Log,
                        () => Volatile.Read(ref disposed) != 0, now.Date);
                }
                catch (Exception ex)
                {
                    Log("磁盘 " + volume.Key + " 清理中止：" + ex, true);
                }
            }
        }

        /// <summary>判断本地计划时间是否已到且当天尚未执行，防止分钟轮询导致重复清理。</summary>
        /// <param name="now">当前本地日期和时间。</param>
        /// <param name="scheduledTime">当日计划时间，调用前须保证位于 00:00 至 23:59。</param>
        /// <param name="lastRunDate">最近执行日期；没有记录时传 DateTime.MinValue。</param>
        /// <returns>已到计划时间且最近执行日期早于今天时为 true；当天执行过或时钟回拨时为 false。</returns>
        internal static bool IsDue(DateTime now, TimeSpan scheduledTime, DateTime lastRunDate)
        {
            return now.TimeOfDay >= scheduledTime && lastRunDate.Date < now.Date;
        }

        /// <summary>将执行日期通过临时文件原子替换保存，确保程序重启后不会重复执行当天计划。</summary>
        /// <remarks>仅在后台运行线程调用；临时文件和状态文件同目录，异常向本轮调度传播并中止删除。</remarks>
        private void SaveRunDates()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(statePath));
            string temporaryPath = statePath + ".tmp";
            new XDocument(new XElement("ImageCleanupState", lastRunDates.Select(item => new XElement("Root",
                new XAttribute("path", item.Key), new XAttribute("date", item.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))))).Save(temporaryPath);
            if (File.Exists(statePath))
                File.Replace(temporaryPath, statePath, null);
            else
                File.Move(temporaryPath, statePath);
        }

        /// <summary>规范化图片保存根目录，拒绝空路径、相对路径、网络路径和整盘根目录，限定删除边界。</summary>
        /// <param name="path">已保存的图片根目录，须为本机磁盘上的绝对子目录；允许目录暂不存在。</param>
        /// <returns>去除末尾分隔符后的绝对目录路径。</returns>
        /// <exception cref="InvalidDataException">路径不是明确的本机磁盘子目录。</exception>
        /// <remarks>本方法不创建目录、不修改文件；后续访问前还须检查目录链接。</remarks>
        internal static string NormalizeImageRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)
                || path.StartsWith(@"\\", StringComparison.Ordinal) || path.Length < 3 || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
                throw new InvalidDataException("图片清理路径必须为本机磁盘上的绝对子目录。");
            string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullPath, Path.GetPathRoot(fullPath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不能把整个磁盘根目录作为图片清理目录。");
            return fullPath;
        }

        /// <summary>读取磁盘最新的实际已用比例，使用总剩余空间计算，避免将用户配额当作磁盘使用量。</summary>
        /// <param name="driveRoot">本机磁盘根路径，例如 D:\。</param>
        /// <returns>0 至 1 的已用空间比例。</returns>
        /// <exception cref="IOException">磁盘未就绪或总容量无效。</exception>
        private static double GetDiskUsage(string driveRoot)
        {
            var drive = new DriveInfo(driveRoot);
            if (!drive.IsReady || drive.TotalSize <= 0)
                throw new IOException("图片保存磁盘未就绪或容量无效。");
            return (double)(drive.TotalSize - drive.TotalFreeSpace) / drive.TotalSize;
        }

        /// <summary>合并同一磁盘的所有图片根目录，超过阈值后整天删除各产品最旧的数据，每天删除后刷新容量。</summary>
        /// <param name="imageRoots">同一磁盘上的保存根目录集合；允许为空，重复路径会去重。</param>
        /// <param name="getDiskUsage">返回该磁盘最新已用比例的非空回调；每删除一天后重新调用。</param>
        /// <param name="log">非空日志回调；第二个参数表示警告。</param>
        /// <param name="isStopping">非空关闭检查回调，为 true 时不再删除后续目录。</param>
        /// <param name="today">本轮本地日期，今天及未来日期一律保留；删除前还会核对实际系统日期。</param>
        /// <remarks>
        /// 只识别根目录下第二层严格 yyyy-MM-dd 格式的目录，整天删除包含的图片和配套数据。
        /// 先检查完整日期目录树没有重解析点再递归删除；任何同日目录删除失败时停止，不跳过失败日期删除更新数据。
        /// 仅在后台串行调用；不锁定检测线程。历史目录应当已停止写入，遇到占用或权限异常记录并停止。
        /// </remarks>
        internal static void CleanupDisk(IEnumerable<string> imageRoots, Func<double> getDiskUsage,
            Action<string, bool> log, Func<bool> isStopping, DateTime today)
        {
            double usage = getDiskUsage();
            log("磁盘检查，已用空间 " + usage.ToString("P2") + "。", false);
            if (usage <= UsageLimit || isStopping())
                return;

            var days = new SortedDictionary<DateTime, List<KeyValuePair<string, string>>>();
            foreach (string root in imageRoots.Select(NormalizeImageRoot).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (isStopping())
                    return;
                if (!Directory.Exists(root))
                    continue;
                EnsureNoLinkedAncestors(root);
                foreach (string product in Directory.GetDirectories(root))
                {
                    if (isStopping())
                        return;
                    EnsureNoLinkedAncestors(product);
                    foreach (string directory in Directory.GetDirectories(product))
                    {
                        if (DateTime.TryParseExact(Path.GetFileName(directory), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out DateTime date) && date < today.Date)
                        {
                            if (!days.TryGetValue(date, out var paths))
                                days[date] = paths = new List<KeyValuePair<string, string>>();
                            paths.Add(new KeyValuePair<string, string>(root, directory));
                        }
                    }
                }
            }

            foreach (var day in days)
            {
                if (isStopping())
                    return;
                // 系统时间回拨到历史日期时也不能删除当日仍可能写入的数据。
                if (day.Key >= DateTime.Today)
                    break;
                bool failed = false;
                foreach (var entry in day.Value)
                {
                    if (isStopping())
                        return;
                    try
                    {
                        DeleteDateDirectory(entry.Key, entry.Value, day.Key);
                        log("已删除历史图片目录：" + entry.Value, false);
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        log("无法删除历史图片目录 " + entry.Value + "：" + ex, true);
                    }
                }
                usage = getDiskUsage();
                log("完成 " + day.Key.ToString("yyyy-MM-dd") + " 日期清理，磁盘已用空间 " + usage.ToString("P2") + "。", false);
                if (usage < UsageLimit)
                    return;
                if (failed)
                {
                    log("最旧日期未能完整删除，停止清理；磁盘已用空间仍为 " + usage.ToString("P2") + "。", true);
                    return;
                }
            }
            log("历史图片已清理完或没有可删除的历史日期，磁盘已用空间仍为 " + usage.ToString("P2")
                + "；保留当天图片，请检查磁盘中的其他数据。", true);
        }

        /// <summary>验证目标恰好位于图片根目录的产品／日期层级，再验证目录树没有链接并删除整日目录。</summary>
        /// <param name="root">已规范化的图片保存根目录。</param>
        /// <param name="directory">待删除的日期目录；须为 root 下第二层目录。</param>
        /// <param name="date">目录名称所表达的历史日期，须与目录名严格相符。</param>
        /// <exception cref="IOException">目录边界不符、存在重解析点，或底层枚举、删除失败。</exception>
        /// <remarks>删除为永久删除。目录在检查后被外部程序替换仍可能导致 I/O 失败，调用方必须记录异常并停止后续日期清理。</remarks>
        private static void DeleteDateDirectory(string root, string directory, DateTime date)
        {
            string fullPath = Path.GetFullPath(directory);
            var target = new DirectoryInfo(fullPath);
            if (!string.Equals(target.Parent?.Parent?.FullName, root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(target.Name, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal))
                throw new IOException("拒绝删除图片根目录边界之外的目标：" + fullPath);
            EnsureNoLinkedAncestors(fullPath);
            var pending = new Stack<string>();
            pending.Push(fullPath);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("日期目录包含目录链接，已停止删除：" + current);
                foreach (string child in Directory.GetDirectories(current))
                    pending.Push(child);
            }
            Directory.Delete(fullPath, true);
        }

        /// <summary>检查目录及其全部上级目录，阻止通过符号链接、挂载点或联接跳出图片磁盘及保存边界。</summary>
        /// <param name="path">必须存在的绝对目录路径；本方法不跟随目录链接。</param>
        /// <exception cref="IOException">任意一级目录为重解析点，或读取目录属性失败。</exception>
        private static void EnsureNoLinkedAncestors(string path)
        {
            for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("图片路径包含目录链接，已停止清理：" + directory.FullName);
        }

        /// <summary>调用业务日志入口；日志写入失败时保留调试输出，避免后台日志异常终止应用。</summary>
        /// <param name="message">中文业务消息或包含完整异常的错误信息。</param>
        /// <param name="warning">true 表示警告，false 表示普通运行记录。</param>
        private void Log(string message, bool warning)
        {
            try
            {
                writeLog(message, warning);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("图片自动清理日志写入失败：" + ex + "；原消息：" + message);
            }
        }

        /// <summary>撤销后续计时并请求当前清理停止，避免关闭窗口后继续开始新的日期目录删除。</summary>
        /// <remarks>允许重复调用，可在 UI 线程调用且不等待磁盘 I/O；已进入的单次目录删除仍会完成。</remarks>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                timer.Dispose();
        }
    }
}
