using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace SystemMonitor
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _timer;
        private readonly PerformanceCounter? _cpuCounter;
        private readonly PerformanceCounter? _diskReadCounter;
        private readonly PerformanceCounter? _diskWriteCounter;
        
        private DateTime _lastUpdate;
        private long _lastNetworkSent, _lastNetworkRecv;
        private DateTime _lastNetworkTime = DateTime.MinValue;

        private double _cpuAlertThreshold = 90;
        private double _memAlertThreshold = 90;
        private double _diskAlertThreshold = 90;
        
        private bool _cpuAlertShown, _memAlertShown, _diskAlertShown;
        private string _alertConfigPath;

        public string CPUName { get; set; } = "";
        public int CPUCores { get; set; }
        public int CPULogicalProcessors { get; set; }
        public double CPUMaxSpeed { get; set; }
        public double CPUUsage { get; set; }
        
        public long TotalPhysicalMemory { get; set; }
        public long AvailablePhysicalMemory { get; set; }
        public double MemoryUsagePercent { get; set; }
        
        public long DiskTotalSize { get; set; }
        public long DiskFreeSpace { get; set; }
        public double DiskUsagePercent { get; set; }
        
        public string GPUName { get; set; } = "";
        public long GPUAdapterRAM { get; set; }
        
        public string OSName { get; set; } = "";
        public string ComputerName { get; set; } = "";
        public string SystemType { get; set; } = "";
        public TimeSpan SystemUptime { get; set; }
        
        public long NetworkSent { get; set; }
        public long NetworkReceived { get; set; }

        [DllImport("kernel32.dll")]
        private static extern long GetTickCount64();

        public MainWindow()
        {
            InitializeComponent();
            
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            _alertConfigPath = Path.Combine(exeDir, "alert_config.txt");
            LoadAlertConfig();

            ComputerNameText.Text = $"计算机名: {Environment.MachineName}";
            ComputerName = Environment.MachineName;

            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
                _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
                _cpuCounter.NextValue();
                _diskReadCounter.NextValue();
                _diskWriteCounter.NextValue();
            }
            catch { }

            _lastUpdate = DateTime.Now;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += Timer_Tick;
            _timer.Start();

            Refresh();
            UpdateUI();
            ShowWelcome();
        }

        private void ShowWelcome()
        {
            MessageBox.Show(
                $"SystemMonitor 便携版\n\n" +
                $"计算机: {ComputerName}\n" +
                $"操作系统: {OSName}\n\n" +
                $"此版本使用Windows原生弹窗显示信息。\n" +
                $"告警阈值: CPU>{_cpuAlertThreshold}% 内存>{_memAlertThreshold}% 磁盘>{_diskAlertThreshold}%",
                "欢迎使用",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void LoadAlertConfig()
        {
            try
            {
                if (File.Exists(_alertConfigPath))
                {
                    var lines = File.ReadAllLines(_alertConfigPath);
                    foreach (var line in lines)
                    {
                        if (line.StartsWith("CPU=")) double.TryParse(line.Substring(4), out _cpuAlertThreshold);
                        if (line.StartsWith("Memory=")) double.TryParse(line.Substring(7), out _memAlertThreshold);
                        if (line.StartsWith("Disk=")) double.TryParse(line.Substring(5), out _diskAlertThreshold);
                    }
                }
            }
            catch { }
        }

        private void SaveAlertConfig()
        {
            try
            {
                File.WriteAllText(_alertConfigPath, 
                    $"CPU={_cpuAlertThreshold}\nMemory={_memAlertThreshold}\nDisk={_diskAlertThreshold}");
            }
            catch { }
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            Refresh();
            UpdateUI();
            CheckAlerts();
        }

        private void Refresh()
        {
            try
            {
                try { CPUUsage = _cpuCounter?.NextValue() ?? 0; }
                catch { CPUUsage = 0; }

                try
                {
                    using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_OperatingSystem");
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        TotalPhysicalMemory = Convert.ToInt64(obj["TotalVisibleMemorySize"]) * 1024;
                        AvailablePhysicalMemory = Convert.ToInt64(obj["FreePhysicalMemory"]) * 1024;
                        MemoryUsagePercent = Math.Round((1 - (double)AvailablePhysicalMemory / TotalPhysicalMemory) * 100, 1);
                    }
                }
                catch { }

                try
                {
                    foreach (DriveInfo drive in DriveInfo.GetDrives())
                    {
                        if (drive.IsReady && drive.DriveType == DriveType.Fixed)
                        {
                            DiskTotalSize = drive.TotalSize;
                            DiskFreeSpace = drive.AvailableFreeSpace;
                            DiskUsagePercent = Math.Round((1 - (double)DiskFreeSpace / DiskTotalSize) * 100, 1);
                            break;
                        }
                    }
                }
                catch { }

                var (netSent, netRecv) = GetNetworkIO();
                if (_lastNetworkTime != DateTime.MinValue)
                {
                    double elapsed = (DateTime.Now - _lastNetworkTime).TotalSeconds;
                    if (elapsed > 0)
                    {
                        NetworkSent = (long)((netSent - _lastNetworkSent) / elapsed);
                        NetworkReceived = (long)((netRecv - _lastNetworkRecv) / elapsed);
                    }
                }
                _lastNetworkSent = netSent;
                _lastNetworkRecv = netRecv;
                _lastNetworkTime = DateTime.Now;

                if ((DateTime.Now - _lastUpdate).TotalSeconds >= 5)
                {
                    RefreshBasicInfo();
                    _lastUpdate = DateTime.Now;
                }
            }
            catch { }
        }

        private (long sent, long recv) GetNetworkIO()
        {
            long sent = 0, recv = 0;
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT BytesSentPerSec, BytesReceivedPerSec FROM Win32_PerfFormattedData_Tcpip_NetworkInterface");
                foreach (ManagementObject obj in searcher.Get())
                {
                    sent += Convert.ToInt64(obj["BytesSentPerSec"]);
                    recv += Convert.ToInt64(obj["BytesReceivedPerSec"]);
                }
            }
            catch { }
            return (sent, recv);
        }

        private void RefreshBasicInfo()
        {
            try
            {
                using var cpuSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_Processor");
                foreach (ManagementObject obj in cpuSearcher.Get())
                {
                    CPUName = obj["Name"]?.ToString() ?? "Unknown";
                    CPUCores = Convert.ToInt32(obj["NumberOfCores"]);
                    CPULogicalProcessors = Convert.ToInt32(obj["NumberOfLogicalProcessors"]);
                    CPUMaxSpeed = Convert.ToDouble(obj["MaxClockSpeed"]);
                }

                using var gpuSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_VideoController");
                foreach (ManagementObject obj in gpuSearcher.Get())
                {
                    GPUName = obj["Name"]?.ToString() ?? "Unknown";
                    if (obj["AdapterRAM"] != null)
                        GPUAdapterRAM = Convert.ToInt64(obj["AdapterRAM"]);
                    break;
                }

                using var osSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_OperatingSystem");
                foreach (ManagementObject obj in osSearcher.Get())
                {
                    OSName = obj["Caption"]?.ToString() ?? "Unknown";
                    SystemType = obj["OSArchitecture"]?.ToString() ?? "Unknown";
                }

                long tickCount = GetTickCount64();
                SystemUptime = TimeSpan.FromMilliseconds(tickCount);
            }
            catch { }
        }

        private void UpdateUI()
        {
            CpuText.Text = $"{CPUUsage:0.#}%";
            MemText.Text = $"{MemoryUsagePercent:0.#}%";
            DiskText.Text = $"{DiskUsagePercent:0.#}%";
            long totalNet = NetworkSent + NetworkReceived;
            NetText.Text = $"{FormatBytes(totalNet)}/s";
            LastUpdateText.Text = $"最后更新: {DateTime.Now:HH:mm:ss}";
            
            CpuText.Foreground = CPUUsage >= _cpuAlertThreshold ? 
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(249, 80, 80)) :
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(249, 226, 175));
            MemText.Foreground = MemoryUsagePercent >= _memAlertThreshold ? 
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(249, 80, 80)) :
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(166, 227, 161));
            DiskText.Foreground = DiskUsagePercent >= _diskAlertThreshold ? 
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(249, 80, 80)) :
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(137, 180, 250));
        }

        private void CheckAlerts()
        {
            if (CPUUsage >= _cpuAlertThreshold && !_cpuAlertShown)
            {
                _cpuAlertShown = true;
                MessageBox.Show($"CPU使用率过高!\n\n当前: {CPUUsage:0.#}%\n阈值: {_cpuAlertThreshold}%\n\n请注意系统负载情况。",
                    "CPU告警", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (CPUUsage < _cpuAlertThreshold - 10) _cpuAlertShown = false;

            if (MemoryUsagePercent >= _memAlertThreshold && !_memAlertShown)
            {
                _memAlertShown = true;
                MessageBox.Show($"内存使用率过高!\n\n当前: {MemoryUsagePercent:0.#}%\n阈值: {_memAlertThreshold}%\n\n可用: {FormatBytes(AvailablePhysicalMemory)}\n总计: {FormatBytes(TotalPhysicalMemory)}",
                    "内存告警", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (MemoryUsagePercent < _memAlertThreshold - 10) _memAlertShown = false;

            if (DiskUsagePercent >= _diskAlertThreshold && !_diskAlertShown)
            {
                _diskAlertShown = true;
                MessageBox.Show($"磁盘空间不足!\n\n当前使用率: {DiskUsagePercent:0.#}%\n阈值: {_diskAlertThreshold}%\n\n可用空间: {FormatBytes(DiskFreeSpace)}\n总容量: {FormatBytes(DiskTotalSize)}",
                    "磁盘告警", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (DiskUsagePercent < _diskAlertThreshold - 10) _diskAlertShown = false;
        }

        private void ShowSystemInfo_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show($@"【系统信息】
━━━━━━━━━━━━━━━━━━━━━
操作系统: {OSName}
系统架构: {SystemType}
计算机名: {ComputerName}
运行时长: {FormatUptime(SystemUptime)}
用户名: {Environment.UserName}
.NET版本: {Environment.Version}
当前时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}", "系统信息", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ShowHardwareInfo_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show($@"【硬件信息】
━━━━━━━━━━━━━━━━━━━━━
【处理器】
名称: {CPUName}
核心: {CPUCores}核心 / {CPULogicalProcessors}线程
频率: {CPUMaxSpeed / 1000:0.##} GHz
当前使用率: {CPUUsage:0.#}%

【内存】
总计: {FormatBytes(TotalPhysicalMemory)}
已用: {FormatBytes(TotalPhysicalMemory - AvailablePhysicalMemory)}
可用: {FormatBytes(AvailablePhysicalMemory)}
使用率: {MemoryUsagePercent:0.#}%

【磁盘】
总容量: {FormatBytes(DiskTotalSize)}
可用空间: {FormatBytes(DiskFreeSpace)}
使用率: {DiskUsagePercent:0.#}%

【显卡】
名称: {GPUName}
显存: {(GPUAdapterRAM > 0 ? FormatBytes(GPUAdapterRAM) : "N/A")}", "硬件信息", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void SetAlert_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                $"当前告警阈值:\n\nCPU: {_cpuAlertThreshold}%\n内存: {_memAlertThreshold}%\n磁盘: {_diskAlertThreshold}%\n\n点击\"是\"将阈值降低到80%\n点击\"否\"将阈值提高到95%\n点击\"取消\"关闭",
                "告警设置", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                _cpuAlertThreshold = 80;
                _memAlertThreshold = 80;
                _diskAlertThreshold = 80;
            }
            else if (result == MessageBoxResult.No)
            {
                _cpuAlertThreshold = 95;
                _memAlertThreshold = 95;
                _diskAlertThreshold = 95;
            }

            SaveAlertConfig();
            _cpuAlertShown = _memAlertShown = _diskAlertShown = false;
            
            MessageBox.Show($"告警阈值已更新:\n\nCPU: {_cpuAlertThreshold}%\n内存: {_memAlertThreshold}%\n磁盘: {_diskAlertThreshold}%\n\n配置已保存到程序目录。",
                "设置完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            Refresh();
            UpdateUI();
            MessageBox.Show($"数据已刷新\n\nCPU: {CPUUsage:0.#}%\n内存: {MemoryUsagePercent:0.#}%\n磁盘: {DiskUsagePercent:0.#}%\n网络: {FormatBytes(NetworkSent + NetworkReceived)}/s",
                "刷新完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void RunBenchmark_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "即将开始性能跑分测试\n\n测试项目：\n• CPU运算性能\n• 内存读写速度\n• 磁盘读写速度\n\n注意：测试过程中系统可能会卡顿，请耐心等待。\n\n是否继续？",
                "性能跑分", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            StatusText.Text = "正在跑分测试中...";
            Mouse.OverrideCursor = Cursors.Wait;

            try
            {
                // CPU跑分
                StatusText.Text = "测试CPU性能...";
                MessageBox.Show("开始CPU测试...", "跑分", MessageBoxButton.OK, MessageBoxImage.Information);
                var cpuScore = BenchmarkCPU();

                // 内存跑分
                StatusText.Text = "测试内存速度...";
                MessageBox.Show("开始内存测试...", "跑分", MessageBoxButton.OK, MessageBoxImage.Information);
                var memScore = BenchmarkMemory();

                // 磁盘跑分
                StatusText.Text = "测试磁盘速度...";
                MessageBox.Show("开始磁盘测试...", "跑分", MessageBoxButton.OK, MessageBoxImage.Information);
                var diskScore = BenchmarkDisk();

                // 综合评分
                int totalScore = (int)((cpuScore * 0.4) + (memScore * 0.3) + (diskScore * 0.3));
                string grade = GetGrade(totalScore);

                string report = $@"━━━━━━━━━━━━━━━━━━━━━━━━━━━
【性能跑分报告】
━━━━━━━━━━━━━━━━━━━━━━━━━━━

【CPU运算】    {cpuScore} 分
  核心数: {CPULogicalProcessors}线程
  频率: {CPUMaxSpeed / 1000:0.##} GHz

【内存读写】  {memScore} 分
  总容量: {FormatBytes(TotalPhysicalMemory)}

【磁盘读写】  {diskScore} 分
  容量: {FormatBytes(DiskTotalSize)}

━━━━━━━━━━━━━━━━━━━━━━━━━━━
【综合评分】  {totalScore} 分
【性能等级】  {grade}
━━━━━━━━━━━━━━━━━━━━━━━━━━━
测试时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}
";

                MessageBox.Show(report, "跑分完成", MessageBoxButton.OK, MessageBoxImage.Information);

                // 保存成绩
                SaveScore(totalScore, cpuScore, memScore, diskScore);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"跑分过程出错:\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                StatusText.Text = "系统监测中...";
                Mouse.OverrideCursor = null;
            }
        }

        private int BenchmarkCPU()
        {
            const int iterations = 50000000;
            double result = 0;

            // 浮点运算测试
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < iterations; i++)
            {
                result += Math.Sqrt(i) * Math.Sin(i) * Math.Cos(i);
            }
            sw.Stop();
            double floatTime = sw.Elapsed.TotalMilliseconds;

            // 整数运算测试
            sw.Restart();
            long intResult = 0;
            for (int i = 0; i < iterations; i++)
            {
                intResult += (i * i) / (i + 1);
            }
            sw.Stop();
            double intTime = sw.Elapsed.TotalMilliseconds;

            // 根据耗时计算分数（越快分数越高）
            double avgTime = (floatTime + intTime) / 2;
            int score = Math.Max(100, Math.Min(10000, (int)(10000 / (avgTime / 1000))));

            // 多核加成
            score = (int)(score * (1 + (CPULogicalProcessors - 1) * 0.1));

            return Math.Min(score, 10000);
        }

        private int BenchmarkMemory()
        {
            const int size = 100 * 1024 * 1024; // 100MB
            byte[] buffer = new byte[size];
            byte[] copy = new byte[size];

            // 写入测试
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < size; i += 4096)
            {
                buffer[i] = (byte)(i & 0xFF);
            }
            sw.Stop();
            double writeTime = sw.Elapsed.TotalMilliseconds;

            // 读取测试
            sw.Restart();
            long sum = 0;
            for (int i = 0; i < size; i += 4096)
            {
                sum += buffer[i];
            }
            sw.Stop();
            double readTime = sw.Elapsed.TotalMilliseconds;

            // 复制测试
            sw.Restart();
            Array.Copy(buffer, copy, size);
            sw.Stop();
            double copyTime = sw.Elapsed.TotalMilliseconds;

            // 计算速度 MB/s
            double totalTime = writeTime + readTime + copyTime;
            double speed = (size * 3 / 1024.0 / 1024.0) / (totalTime / 1000.0);

            // 根据速度计算分数
            int score = (int)(speed * 100);

            buffer = null;
            copy = null;
            GC.Collect();

            return Math.Min(score, 10000);
        }

        private int BenchmarkDisk()
        {
            string tempDir = Path.GetTempPath();
            string testFile = Path.Combine(tempDir, "bench_test_" + Guid.NewGuid().ToString("N") + ".dat");
            const int size = 50 * 1024 * 1024; // 50MB
            byte[] buffer = new byte[size];
            new Random().NextBytes(buffer);

            try
            {
                // 写入测试
                var sw = Stopwatch.StartNew();
                File.WriteAllBytes(testFile, buffer);
                sw.Stop();
                double writeTime = sw.Elapsed.TotalMilliseconds;
                double writeSpeed = size / 1024.0 / 1024.0 / (writeTime / 1000.0);

                // 读取测试
                sw.Restart();
                byte[] read = File.ReadAllBytes(testFile);
                sw.Stop();
                double readTime = sw.Elapsed.TotalMilliseconds;
                double readSpeed = size / 1024.0 / 1024.0 / (readTime / 1000.0);

                // 平均速度
                double avgSpeed = (writeSpeed + readSpeed) / 2;

                // 根据速度计算分数
                int score = (int)(avgSpeed * 500);

                return Math.Min(score, 10000);
            }
            finally
            {
                try { if (File.Exists(testFile)) File.Delete(testFile); } catch { }
                buffer = null;
                GC.Collect();
            }
        }

        private string GetGrade(int score)
        {
            return score switch
            {
                >= 8000 => "SS - 顶级性能",
                >= 6000 => "S  - 优秀",
                >= 4000 => "A  - 良好",
                >= 2000 => "B  - 一般",
                _ => "C  - 较弱"
            };
        }

        private void SaveScore(int total, int cpu, int mem, int disk)
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string scoreFile = Path.Combine(exeDir, "benchmark_history.txt");
                string record = $"\n[{DateTime.Now:yyyy-MM-dd HH:mm}] 总分:{total} CPU:{cpu} 内存:{mem} 磁盘:{disk}";
                File.AppendAllText(scoreFile, record);
            }
            catch { }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "0 B";
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            int order = 0;
            double size = bytes;
            while (size >= 1024 && order < sizes.Length - 1) { order++; size /= 1024; }
            return $"{size:0.##} {sizes[order]}";
        }

        private static string FormatUptime(TimeSpan uptime)
        {
            if (uptime.TotalDays >= 1) return $"{(int)uptime.TotalDays}天 {uptime.Hours}小时";
            else if (uptime.TotalHours >= 1) return $"{(int)uptime.TotalHours}小时 {uptime.Minutes}分钟";
            else return $"{(int)uptime.TotalMinutes}分钟";
        }

        protected override void OnClosed(EventArgs e)
        {
            _timer.Stop();
            _cpuCounter?.Dispose();
            _diskReadCounter?.Dispose();
            _diskWriteCounter?.Dispose();
            base.OnClosed(e);
        }
    }
}
