using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LocalLLMConsole.Views;

namespace LocalLLMConsole
{
    /// <summary>页面切入回调接口</summary>
    public interface IAppPage
    {
        void OnNavigatedTo();
    }

    /// <summary>模态弹窗内容接口</summary>
    public interface IDialogContent
    {
        event Action<bool> Finished;
        void OnShown();
    }

    /// <summary>
    /// 全局窗口框架：自绘标题栏 / 固定导航 / 状态栏 / 页面容器 / 托盘 / 模态弹窗调度
    /// 任何页面切换同步三处：主内容区、导航选中态、状态栏右段（蓝图 3.4 铁律）
    /// </summary>
    public partial class MainWindow : Window
    {
        public static MainWindow Current { get; private set; }

        private static readonly string[] PageNames =
        {
            "模型控制面板", "AI 聊天对话页", "预设快捷指令面板", "Modelfile 可视化编辑器"
        };

        private readonly UserControl[] _pages = new UserControl[4];
        private int _currentIndex = -1;
        private bool _syncingNav;
        private bool _generating;
        private bool _trayCreated;
        private bool _trayTipShown;

        private System.Windows.Forms.NotifyIcon _trayIcon;
        private System.Windows.Forms.ContextMenuStrip _trayMenu;

        // ============ 自管全屏（无边框 + WindowChrome 下，系统 Maximized 会因 ResizeBorderThickness 外延 8px 被任务栏截底） ============
        private bool _isMaximized;                          // 自定义最大化标记，不使用 WindowState.Maximized（会导致底部被任务栏遮挡 经验1514908）
        private double _restoreLeft, _restoreTop, _restoreW, _restoreH; // 还原时的 Normal 尺寸位置

        // ============ 底部性能状态栏 ============
        private DispatcherTimer _perfTimer;
        private PerformanceCounter _cpuCounter;     // 全局 CPU 占用
        private Process _selfProcess;               // 自身进程（取内存）
        private DateTime _cpuLastSample = DateTime.MinValue;
        private TimeSpan _cpuLastTotal = TimeSpan.Zero;
        private double _cpuCachedPct;               // 最近一次 CPU 采样百分比（0-100，-1 表示无数据）
        private long _totalPhysMemoryBytes;         // 本机物理内存总容量（初始化一次，用于内存%计算）
        private long _availPhysMemoryBytes;         // 最近一次采样：可用物理内存（字节），用于全局已用%
        private static readonly HttpClient _http = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(400), // 1 秒刷新周期内必须返回，给 UI 留 600ms
            MaxResponseContentBufferSize = 1024
        };
        private bool _olPending;                    // 防止 Ollama HTTP 查询堆积

        // ---- GPU (NVML P/Invoke 延迟加载) ----
        private enum NvmlReturn { SUCCESS = 0 }
        [StructLayout(LayoutKind.Sequential)] private struct nvmlUtilization_t { public uint gpu; public uint memory; }
        [StructLayout(LayoutKind.Sequential)] private struct nvmlMemory_t { public ulong total; public ulong free; public ulong used; }
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlInit_v2();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetCount_v2(ref uint count);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, ref IntPtr handle);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, ref nvmlUtilization_t util);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, ref nvmlMemory_t mem);
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlShutdown();
        private enum NvmlInitState { Unknown = 0, Failed = -1, Ready = 1 }
        private NvmlInitState _nvmlState = NvmlInitState.Unknown;
        private IntPtr _nvmlDevice0;                // 第一张 GPU 句柄（若有）
        private double _nvmlCachedPct = -1;         // GPU 使用率 -1 表示无数据
        private double _nvmlCachedMemMB = -1;       // GPU 已用显存 MB，-1 表示无数据

        // ---- GPU 通用回退：Windows GPU Engine 性能计数器（适用 AMD/NVIDIA/Intel 任意显卡，NVML 不可用时启用） ----
        private PerformanceCounterCategory _gpuPerfCat;        // GPU Engine 计数器类别（延迟初始化一次）
        private PerformanceCounter[] _gpuPerfCounters;         // 缓存所有引擎实例的计数器，避免每 Tick 重建
        private DateTime _gpuPerfRefreshAt = DateTime.MinValue; // 实例列表刷新时间戳（进程进出会导致实例名变化）
        private bool _gpuPerfFirstSample = true;                 // 新建/刷新计数器后首次 NextValue 返回 0，需丢弃

        // ---- CPU 温度回退：AMD ADL（atiadlxx.dll，AMD 显卡/APU 专用；MSAcpi 不可用时启用） ----
        private enum AdlState { Unknown = 0, Failed = -1, Ready = 1 }
        private AdlState _adlState = AdlState.Unknown;
        // ADL 要求传入内存分配回调（void* alloc(int)），用静态字段持有委托避免 GC 回收导致非法函数指针
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr AdlMallocCallback(int size);
        private static readonly AdlMallocCallback _adlAlloc = new AdlMallocCallback(AdlMalloc);
        private static IntPtr AdlMalloc(int size) => Marshal.AllocHGlobal(size);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL_Main_Control_Create(AdlMallocCallback callback, int iIsPreAdalinited);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL_Main_Control_Destroy();
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL_Overdrive5_Temperature_Get(int adapterIndex, ref int temperature);

        // ---- 历史曲线（上半区 Canvas + Polyline：CPU 蓝线 / GPU 青线，60 点环形缓存；用 Polyline 而非 InkCanvas：InkCanvas 的 Stroke 构造时会拷贝 StylusPoints，增量修改集合不刷新画面——根因导致“曲线永远看不见”） ----
        private const int ChartPoints = 60;          // 60 秒采样：达到 60 点上限后丢弃最旧点，曲线向左滑动
        private readonly Queue<double> _chartCpu = new Queue<double>(ChartPoints + 1);
        private readonly Queue<double> _chartGpu = new Queue<double>(ChartPoints + 1);
        private readonly PointCollection _ptsCpu = new PointCollection();
        private readonly PointCollection _ptsGpu = new PointCollection();
        private double _chartLastW, _chartLastH;    // 上一次画布尺寸，变了就全量重绘
        private int _chartTickCount;                 // 前 2 Tick 补 0 保证首秒即刻有 2 个点 = 曲线立即可见（原 Count<2 return 会空白数秒）

        public MainWindow()
        {
            InitializeComponent();
            Current = this;
            _trayTipShown = AppServices.Settings.Data.TrayTipShown;
            Loaded += MainWindow_Loaded;
            StateChanged += (s, e) =>
            {
                // 拦截系统默认 Maximized：WindowStyle=None+WindowChrome 下系统最大化会外延 ResizeBorder 致底部被任务栏遮挡（经验1514908）
                // 强制回退为 Normal，再走自管全屏
                if (WindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                    ApplyCustomMaximize(true);
                }
                MaxGlyph.Text = _isMaximized ? "▣" : "□";
            };
            StartPerformanceMonitor();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            NavigateTo(0); // 启动预加载页面 1
        }

        // ==================== 页面调度 ====================

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            // InitializeComponent 解析 Nav0.IsChecked="True" 时会提前触发本事件，此时 PageHost 尚未创建，直接跳过（Loaded 后统一导航）
            if (_syncingNav || _pages == null || PageHost == null) return;
            if (int.TryParse(((System.Windows.Controls.RadioButton)sender).Tag?.ToString(), out int idx))
                NavigateTo(idx);
        }

        /// <summary>程序化 + 导航共用的页面切换入口（同步三处）</summary>
        public void NavigateTo(int idx)
        {
            if (idx < 0 || idx > 3) return;
            if (idx == _currentIndex && _pages[idx] != null) return;

            BuildPageIfNeeded(idx);

            _syncingNav = true;
            var nav = (System.Windows.Controls.RadioButton)FindName("Nav" + idx);
            if (nav != null) nav.IsChecked = true;
            _syncingNav = false;

            var page = _pages[idx];
            PageHost.Content = page;
            PageNameText.Text = PageNames[idx];
            _currentIndex = idx;

            // 150ms 纯淡入（线性，无位移无缩放）
            var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
            page.BeginAnimation(OpacityProperty, anim);

            (page as IAppPage)?.OnNavigatedTo();
        }

        public int CurrentPageIndex => _currentIndex;

        /// <summary>按索引取页面实例（未构建则构建），供跨页面调用</summary>
        public UserControl GetPage(int idx)
        {
            if (idx < 0 || idx > 3) return null;
            BuildPageIfNeeded(idx);
            return _pages[idx];
        }

        private void BuildPageIfNeeded(int idx)
        {
            if (_pages[idx] != null) return;
            switch (idx)
            {
                case 0: _pages[0] = new Page1ModelPanel(); break;
                case 1: _pages[1] = new Page2Chat(); break;
                case 2: _pages[2] = new Page3Prompts(); break;
                case 3: _pages[3] = new Page4Modelfile(); break;
            }
        }

        // ==================== 状态栏 ====================

        /// <summary>服务状态：null=检测中 / true=已连接 / false=未连接</summary>
        public void UpdateServiceStatus(bool? connected)
        {
            if (connected == null)
            {
                StatusLight.Fill = (System.Windows.Media.Brush)FindResource("BrushText2");
                StatusText.Text = "正在检测 Ollama 服务…";
            }
            else if (connected == true)
            {
                StatusLight.Fill = (System.Windows.Media.Brush)FindResource("BrushGreen");
                StatusText.Text = "Ollama 已连接";
            }
            else
            {
                StatusLight.Fill = (System.Windows.Media.Brush)FindResource("BrushRed");
                StatusText.Text = "Ollama 未连接";
            }
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("BrushText2");
        }

        /// <summary>状态栏中段当前模型同步</summary>
        public void UpdateCurrentModel(string model)
        {
            CurrentModelText.Text = string.IsNullOrEmpty(model) ? "当前模型：未选择" : $"当前模型：{model}";
        }

        // ==================== 生成状态联动（裁决 17：生成中预置按钮全禁用） ====================

        public bool IsGenerating => _generating;

        public void NotifyGenerating(bool generating)
        {
            _generating = generating;
            if (_pages[2] is Page3Prompts p3) p3.SetGenerationState(generating);
        }

        // ==================== 标题栏 ====================

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { /* 非可拖拽状态忽略 */ }
            }
        }

        private void ToggleMaximize()
        {
            ApplyCustomMaximize(!_isMaximized);
            MaxGlyph.Text = _isMaximized ? "▣" : "□";
        }

        /// <summary>
        /// 自管全屏/还原：WindowStyle=None+WindowChrome 下不直接用 WindowState.Maximized，
        /// 否则系统默认加 ResizeBorderThickness(6px) 外延造成底部两栏（旧状态 32 + 性能栏 64）被任务栏遮挡。
        /// 全屏时先切 Normal → 保存当前 Bounds → 手动按 SystemParameters.WorkArea 贴齐；
        /// 还原时恢复保存的 Bounds；同步调 WindowChrome ResizeBorderThickness 最大化归零/正常 6，避免拖拽出问题。
        /// </summary>
        private void ApplyCustomMaximize(bool enterMax)
        {
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);

            if (enterMax)
            {
                if (_isMaximized) return;
                // 只在当前是 Normal 时保存还原尺寸。
                if (WindowState == WindowState.Normal)
                {
                    _restoreLeft = Left;
                    _restoreTop = Top;
                    _restoreW = Width;
                    _restoreH = Height;
                }
                // 避免系统边界干扰，强制 Normal，然后贴 WorkArea
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                var wa = SystemParameters.WorkArea;
                Left = wa.Left;
                Top = wa.Top;
                Width = wa.Width;
                Height = wa.Height;
                if (chrome != null) chrome.ResizeBorderThickness = new Thickness(0);
                _isMaximized = true;
            }
            else
            {
                if (!_isMaximized) return;
                _isMaximized = false;
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                double rw = _restoreW > MinWidth ? _restoreW : 1280;
                double rh = _restoreH > MinHeight ? _restoreH : 800;
                Width = rw;
                Height = rh;
                // 恢复之前的位置（越界保护：不超出主屏工作区）
                var wa = SystemParameters.WorkArea;
                double rl = _restoreLeft;
                double rt = _restoreTop;
                if (rl + rw > wa.Right) rl = wa.Right - rw;
                if (rt + rh > wa.Bottom) rt = wa.Bottom - rh;
                if (rl < wa.Left) rl = wa.Left;
                if (rt < wa.Top) rt = wa.Top;
                Left = rl;
                Top = rt;
                if (chrome != null) chrome.ResizeBorderThickness = new Thickness(6);
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            // 不执行系统最小化：隐藏窗口转入托盘（蓝图 9.2）
            HideToTray();
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximize();
        }

        private async void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            // 不直接退出，弹二选一弹窗（蓝图 9.3）
            // 注意：必须用 async/await 而非 .GetAwaiter().GetResult()——
            // 后者会阻塞 UI 线程，导致弹窗按钮的 Click 事件无法被 Dispatcher 处理，
            // OnFinished 永不触发、tcs 永不 SetResult，形成死锁使应用卡死。
            var choice = new CloseChoiceDialog();
            bool exit = await ShowDialogAsync(choice);
            if (exit)
                ExitApplication();
            else
                HideToTray();
        }

        // ==================== 托盘 ====================

        private void EnsureTray()
        {
            if (_trayCreated) return;
            _trayCreated = true;

            System.Drawing.Icon icon;
            using (var s = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/app.ico")).Stream)
            {
                icon = new System.Drawing.Icon(s);
            }

            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = icon,
                Text = "Local‑LLM‑Console",
                Visible = true
            };
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Left)
                    ShowMainWindow(); // 裁决 13d：左键单击 = 显示主窗口
            };

            // 右键菜单仅两项，顺序固定（蓝图 9.2）
            _trayMenu = new System.Windows.Forms.ContextMenuStrip();
            _trayMenu.Items.Add("显示主窗口", null, (s, e) => ShowMainWindow());
            _trayMenu.Items.Add("退出程序", null, (s, e) => ExitApplication());
            _trayIcon.ContextMenuStrip = _trayMenu;
        }

        private void HideToTray()
        {
            EnsureTray();
            Hide();
            ShowInTaskbar = false;
            if (!_trayTipShown)
            {
                // 裁决 13e：首次最小化到托盘弹一次气泡
                _trayIcon.BalloonTipTitle = "Local‑LLM‑Console";
                _trayIcon.BalloonTipText = "程序已最小化到托盘，右键图标可显示主窗口";
                _trayIcon.ShowBalloonTip(3000);
                _trayTipShown = true;
                AppServices.Settings.Data.TrayTipShown = true;
                AppServices.Settings.Save();
            }
        }

        public void ShowMainWindow()
        {
            Show();
            ShowInTaskbar = true;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>退出：保存数据、释放托盘图标、退出进程（蓝图 9.1）</summary>
        public void ExitApplication()
        {
            try
            {
                StopPerformanceMonitor();
                AppServices.Settings.Save();
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            }
            catch { /* 清理失败静默 */ }
            // 强制进程退出：避免 System.Windows.Forms.Application.Exit() 与 WPF Application.Current.Shutdown()
            // 混用时相互等待消息循环完成而形成二次死锁；上面已做完所有托管资源清理，直接终止最稳。
            Environment.Exit(0);
        }

        // ==================== 底部性能状态栏（1Hz 低开销刷新，全部 try/catch 静默） ====================

        private void StartPerformanceMonitor()
        {
            try { _selfProcess = Process.GetCurrentProcess(); } catch { _selfProcess = null; }
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpuCounter.NextValue(); // 首次读总是 0，丢弃
            }
            catch { _cpuCounter = null; }

            // 取本机物理内存总量（一次即可）：Microsoft.VisualBasic 跨平台性差 → 用 Win32 GlobalMemoryStatusEx（P/Invoke）
            try
            {
                _totalPhysMemoryBytes = GetTotalPhysicalMemory(out _availPhysMemoryBytes);
            }
            catch { _totalPhysMemoryBytes = 0; _availPhysMemoryBytes = 0; }

            _perfTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _perfTimer.Tick += PerfTimer_Tick;
            _perfTimer.Start();
        }

        private void StopPerformanceMonitor()
        {
            try { _perfTimer?.Stop(); } catch { }
            _perfTimer = null;
            try { _cpuCounter?.Close(); } catch { }
            try { _cpuCounter?.Dispose(); } catch { }
            _cpuCounter = null;
            _selfProcess = null;
            // NVML/ADL 驱动级句柄：不再主动调用 nvmlShutdown / ADL_Main_Control_Destroy。
            // 原因：这类厂商 SDK 的销毁 P/Invoke 在部分驱动版本会挂起 UI 线程（尤其 AMD atiadlxx.dll），
            //       导致退出卡死；而进程退出时 OS 会自动回收这些原生句柄，无泄漏风险，故跳过更安全。
            //       仅状态复位，标记后续不再访问。
            _nvmlState = NvmlInitState.Unknown;
            _nvmlDevice0 = IntPtr.Zero;
            _adlState = AdlState.Unknown;
            // GPU Engine 性能计数器释放（托管对象，Dispose 快且安全）
            if (_gpuPerfCounters != null)
            {
                foreach (var c in _gpuPerfCounters) try { c?.Dispose(); } catch { }
                _gpuPerfCounters = null;
            }
            _gpuPerfCat = null;
        }

        private async void PerfTimer_Tick(object sender, EventArgs e)
        {
            // ① CPU 全局占用（PerformanceCounter 最稳；失败则退回自身进程 CPU/Total 估算）
            try
            {
                if (_cpuCounter != null)
                {
                    double val = _cpuCounter.NextValue();
                    _cpuCachedPct = val >= 0 ? val : _cpuCachedPct;
                }
                else if (_selfProcess != null)
                {
                    _selfProcess.Refresh();
                    var now = DateTime.UtcNow;
                    var total = _selfProcess.TotalProcessorTime;
                    if (_cpuLastSample != DateTime.MinValue)
                    {
                        var deltaMs = (now - _cpuLastSample).TotalMilliseconds;
                        if (deltaMs > 50)
                        {
                            double pct = (total - _cpuLastTotal).TotalMilliseconds / (deltaMs * Environment.ProcessorCount) * 100;
                            if (pct >= 0 && pct <= 100 * Environment.ProcessorCount) _cpuCachedPct = Math.Min(pct, 100);
                        }
                    }
                    _cpuLastSample = now;
                    _cpuLastTotal = total;
                }
            }
            catch { /* CPU 采样失败静默 */ }

            try
            {
                double pct = _cpuCachedPct >= 0 ? _cpuCachedPct : -1;
                PerfCpuText.Text = pct < 0 ? "-- %" : $"{pct,5:0.0} %";
                if (pct >= 85) PerfCpuText.Foreground = (Brush)FindResource("BrushRed");
                else if (pct >= 60) PerfCpuText.Foreground = Brushes.Orange;
                else PerfCpuText.Foreground = Brushes.White;
            }
            catch { }

            // ② 全局内存占用百分比（系统整体已用 / 物理内存总量，与任务管理器内存列同口径）
            try
            {
                // 每 Tick 重新取 avail（total 不变）
                long avail = GetAvailablePhysicalMemory();
                if (avail >= 0) _availPhysMemoryBytes = avail;
                if (_totalPhysMemoryBytes > 0)
                {
                    long used = _totalPhysMemoryBytes - _availPhysMemoryBytes;
                    if (used < 0) used = 0;
                    double memPct = (double)used / _totalPhysMemoryBytes * 100.0;
                    if (memPct < 0) memPct = 0; else if (memPct > 100) memPct = 100;
                    PerfMemText.Text = $"{memPct,5:0.0} %";
                    if (memPct >= 85) PerfMemText.Foreground = (Brush)FindResource("BrushRed");
                    else if (memPct >= 65) PerfMemText.Foreground = Brushes.Orange;
                    else PerfMemText.Foreground = Brushes.White;
                }
                else
                {
                    PerfMemText.Text = "-- %";
                    PerfMemText.Foreground = Brushes.Gray;
                }
            }
            catch { try { PerfMemText.Text = "-- %"; } catch { } }

            // ③ GPU 占用 + 显存：优先 NVML（NVIDIA），失败回退 Windows GPU Engine 性能计数器（适用 AMD/Intel/任意显卡）
            double gpuPct = -1, gpuMemMB = -1;
            try { SampleGpuViaNvml(ref gpuPct, ref gpuMemMB); } catch { }
            // NVML 不可用（如 AMD 集显无 nvml.dll）时，用 GPU Engine 性能计数器取占用（无显存数据）
            if (gpuPct < 0)
            {
                double p = SampleGpuViaPerfCounter();
                if (p >= 0) gpuPct = p;
            }
            _nvmlCachedPct = gpuPct;
            _nvmlCachedMemMB = gpuMemMB;
            try
            {
                if (gpuPct < 0)
                {
                    PerfGpuText.Text = "-- %";
                    PerfGpuText.Foreground = Brushes.Gray;
                }
                else if (gpuMemMB < 0)
                {
                    // AMD/Intel 无显存数据，只显示占用百分比
                    PerfGpuText.Text = $"{gpuPct,5:0.0} %";
                    if (gpuPct >= 95) PerfGpuText.Foreground = (Brush)FindResource("BrushRed");
                    else if (gpuPct >= 75) PerfGpuText.Foreground = Brushes.Orange;
                    else PerfGpuText.Foreground = Brushes.White;
                }
                else
                {
                    PerfGpuText.Text = $"{gpuPct,5:0.0} % / {gpuMemMB,5:0} MB";
                    if (gpuPct >= 95) PerfGpuText.Foreground = (Brush)FindResource("BrushRed");
                    else if (gpuPct >= 75) PerfGpuText.Foreground = Brushes.Orange;
                    else PerfGpuText.Foreground = Brushes.White;
                }
            }
            catch { }

            // ④ Ollama 连通性（HTTP 127.0.0.1:11434/api/tags，超时 400ms；防堆积）
            if (!_olPending)
            {
                _olPending = true;
                bool ok = false;
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:11434/api/tags"))
                    using (var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                    {
                        ok = resp.IsSuccessStatusCode;
                    }
                }
                catch { ok = false; }
                finally { _olPending = false; }

                try
                {
                    if (ok)
                    {
                        PerfOllamaText.Text = "✅ 已连接";
                        PerfOllamaText.Foreground = (Brush)FindResource("BrushGreen");
                    }
                    else
                    {
                        PerfOllamaText.Text = "❌ 离线";
                        PerfOllamaText.Foreground = (Brush)FindResource("BrushRed");
                    }
                }
                catch { }
            }

            // ⑤ CPU 温度：优先 WMI MSAcpi_ThermalZoneTemperature，失败回退 AMD ADL（atiadlxx.dll 读 APU/显卡温度）
            try
            {
                double? temp = ReadCpuTemperature();
                if (!temp.HasValue) temp = SampleTempViaAdl();
                if (temp.HasValue)
                {
                    double t = temp.Value;
                    PerfTempText.Text = $"{t,5:0} ℃";
                    if (t >= 90) PerfTempText.Foreground = (Brush)FindResource("BrushRed");
                    else if (t >= 75) PerfTempText.Foreground = Brushes.Orange;
                    else PerfTempText.Foreground = Brushes.White;
                }
                else
                {
                    PerfTempText.Text = "-- ℃";
                    PerfTempText.Foreground = Brushes.Gray;
                }
            }
            catch { try { PerfTempText.Text = "-- ℃"; } catch { } }

            // ⑥ 历史曲线：入队、超容出队、增量 or 全量 重绘
            try { UpdatePerformanceChart(); } catch { }
        }

        // ==================== GPU NVML 采样 ====================

        /// <summary>
        /// 延迟一次初始化 NVML（仅首次采样调用）。缺驱动/nvml.dll 失败则标记 Failed 永久跳过，避免每 Tick 抛 DllNotFoundException。
        /// 返回通过 ref gpuPct / gpuMemMB 输出；没有合法数据保持 -1。
        /// </summary>
        private void SampleGpuViaNvml(ref double gpuPct, ref double gpuMemMB)
        {
            if (_nvmlState == NvmlInitState.Unknown)
            {
                int rc;
                try { rc = nvmlInit_v2(); }
                catch (DllNotFoundException) { rc = -1; }
                catch (EntryPointNotFoundException) { rc = -1; }
                catch { rc = -1; }
                if (rc != (int)NvmlReturn.SUCCESS)
                {
                    _nvmlState = NvmlInitState.Failed;
                    return;
                }
                uint count = 0;
                try { rc = nvmlDeviceGetCount_v2(ref count); } catch { rc = -1; }
                if (rc != (int)NvmlReturn.SUCCESS || count == 0)
                {
                    _nvmlState = NvmlInitState.Failed;
                    try { nvmlShutdown(); } catch { }
                    return;
                }
                IntPtr h = IntPtr.Zero;
                try { rc = nvmlDeviceGetHandleByIndex_v2(0, ref h); } catch { rc = -1; }
                if (rc != (int)NvmlReturn.SUCCESS || h == IntPtr.Zero)
                {
                    _nvmlState = NvmlInitState.Failed;
                    try { nvmlShutdown(); } catch { }
                    return;
                }
                _nvmlDevice0 = h;
                _nvmlState = NvmlInitState.Ready;
            }
            if (_nvmlState != NvmlInitState.Ready || _nvmlDevice0 == IntPtr.Zero) return;

            var util = new nvmlUtilization_t();
            var mem = new nvmlMemory_t();
            int r1, r2;
            try { r1 = nvmlDeviceGetUtilizationRates(_nvmlDevice0, ref util); } catch { r1 = -1; }
            try { r2 = nvmlDeviceGetMemoryInfo(_nvmlDevice0, ref mem); } catch { r2 = -1; }
            if (r1 == (int)NvmlReturn.SUCCESS) gpuPct = util.gpu;
            if (r2 == (int)NvmlReturn.SUCCESS) gpuMemMB = (long)(mem.used) / (1024.0 * 1024.0);
        }

        // ==================== GPU 通用性能计数器采样（AMD/Intel/任意显卡） ====================

        /// <summary>
        /// 通过 Windows GPU Engine 性能计数器读取 GPU 占用（适用任意显卡，无需厂商 SDK）。
        /// 实例名形如 pid_X_luid_..._phys_0_eng_Y_engtype_Z，按 phys_X_eng_Y 分组求和（同一引擎上多进程占用累加），
        /// 取各引擎之和的最大值 = 总体 GPU 占用%。实例列表每 15 秒刷新一次（进程进出导致变化）。
        /// 失败返回 -1；仅占用率，无显存数据。
        /// </summary>
        private double SampleGpuViaPerfCounter()
        {
            try
            {
                if (_gpuPerfCat == null)
                {
                    try { _gpuPerfCat = new PerformanceCounterCategory("GPU Engine"); }
                    catch { return -1; }
                }

                // 进程进出会增减实例，定时刷新计数器列表
                if (_gpuPerfCounters == null || DateTime.UtcNow - _gpuPerfRefreshAt > TimeSpan.FromSeconds(15))
                {
                    if (_gpuPerfCounters != null)
                        foreach (var c in _gpuPerfCounters) try { c?.Dispose(); } catch { }

                    string[] instances;
                    try { instances = _gpuPerfCat.GetInstanceNames(); }
                    catch { return -1; }
                    var list = new List<PerformanceCounter>(instances.Length);
                    foreach (var inst in instances)
                    {
                        try { list.Add(new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true)); }
                        catch { /* 单个实例构造失败跳过 */ }
                    }
                    _gpuPerfCounters = list.ToArray();
                    _gpuPerfRefreshAt = DateTime.UtcNow;
                    _gpuPerfFirstSample = true; // 新建后首次 NextValue 返回 0，需丢弃
                }

                if (_gpuPerfCounters == null || _gpuPerfCounters.Length == 0) return -1;

                // 首次采样初始化（PerformanceCounter 须两次读取才有效）
                if (_gpuPerfFirstSample)
                {
                    _gpuPerfFirstSample = false;
                    foreach (var c in _gpuPerfCounters) try { c.NextValue(); } catch { }
                    return -1;
                }

                // 按引擎键分组求和，取最大引擎占用
                var engineSums = new Dictionary<string, double>(8);
                foreach (var c in _gpuPerfCounters)
                {
                    double v;
                    try { v = c.NextValue(); } catch { continue; }
                    if (v <= 0) continue;
                    string key = ExtractEngineKey(c.InstanceName);
                    engineSums.TryGetValue(key, out double cur);
                    engineSums[key] = cur + v;
                }

                double max = 0;
                foreach (var val in engineSums.Values)
                    if (val > max) max = val;
                return max > 100 ? 100 : max;
            }
            catch { return -1; }
        }

        /// <summary>从实例名提取引擎键 phys_X_eng_Y（同引擎上多进程占用需累加）</summary>
        private static string ExtractEngineKey(string instanceName)
        {
            if (string.IsNullOrEmpty(instanceName)) return string.Empty;
            int physIdx = instanceName.IndexOf("phys_");
            int engtypeIdx = instanceName.IndexOf("_engtype_");
            if (physIdx < 0 || engtypeIdx < 0 || engtypeIdx <= physIdx) return instanceName;
            return instanceName.Substring(physIdx, engtypeIdx - physIdx);
        }

        // ==================== CPU 温度 AMD ADL 采样 ====================

        /// <summary>
        /// 通过 AMD ADL（atiadlxx.dll）读取 APU/显卡温度（MSAcpi 不可用时的回退方案）。
        /// 延迟一次初始化；缺 atiadlxx.dll / 函数入口缺失 / 初始化失败 → 标记 Failed 永久跳过。
        /// ADL_Overdrive5_Temperature_Get 返回值单位随版本可能是毫摄氏度（÷1000）或 0.1℃（÷10）或直接 ℃，
        /// 用 0-150℃ 合理区间校验自动适配单位。返回 null 表示无数据。
        /// </summary>
        private double? SampleTempViaAdl()
        {
            if (_adlState == AdlState.Unknown)
            {
                int rc;
                try { rc = ADL_Main_Control_Create(_adlAlloc, 0); }
                catch (DllNotFoundException) { _adlState = AdlState.Failed; return null; }
                catch (EntryPointNotFoundException) { _adlState = AdlState.Failed; return null; }
                catch { _adlState = AdlState.Failed; return null; }
                if (rc != 0) { _adlState = AdlState.Failed; return null; }
                _adlState = AdlState.Ready;
            }
            if (_adlState != AdlState.Ready) return null;

            int raw = 0;
            try
            {
                int rc = ADL_Overdrive5_Temperature_Get(0, ref raw);
                if (rc != 0) return null;
            }
            catch (EntryPointNotFoundException) { _adlState = AdlState.Failed; return null; }
            catch (DllNotFoundException) { _adlState = AdlState.Failed; return null; }
            catch { return null; }
            if (raw <= 0) return null;

            // 单位适配：依次尝试毫摄氏度 / 0.1℃ / 直接℃，取落在 0-150℃ 合理区间的首个解释
            double c = raw / 1000.0;
            if (c < 0 || c > 150) { c = raw / 10.0; if (c < 0 || c > 150) { c = raw; if (c < 0 || c > 150) return null; } }
            return c;
        }

        // ==================== 历史曲线 Canvas + Polyline ====================

        /// <summary>
        /// 1Hz 调用：入队新采样点 + 重绘两条 Polyline。
        /// 前 2 Tick 保底补 0，保证启动首 2 秒内至少 2 个点 → 曲线立即可见。
        /// Polyline 绑定到 PointCollection，每次 Clear+重新 Add 就会刷新（不像 InkCanvas Stroke 构造时拷贝 StylusPoints 导致增量无效）。
        /// </summary>
        private void UpdatePerformanceChart()
        {
            if (PerfChartCanvas == null || ChartLineCpu == null || ChartLineGpu == null) return;

            _chartTickCount++;

            // 入队（采样值 -1 用 NaN 表示断线；前 2 Tick 若还没数据则入队 0 保底，确保立即可见 2 点线）
            double cpu = _cpuCachedPct; if (cpu < 0) cpu = double.NaN;
            double gpu = _nvmlCachedPct; if (gpu < 0) gpu = double.NaN;
            if (_chartTickCount <= 2)
            {
                if (double.IsNaN(cpu)) cpu = 0;
                if (double.IsNaN(gpu)) gpu = 0;
            }
            _chartCpu.Enqueue(cpu); if (_chartCpu.Count > ChartPoints) _chartCpu.Dequeue();
            _chartGpu.Enqueue(gpu); if (_chartGpu.Count > ChartPoints) _chartGpu.Dequeue();

            // 尺寸门禁（经验 151077）：Canvas ActualWidth/Height 为 0（窗口布局未完）时跳过，不抛异常。
            double w = PerfChartCanvas.ActualWidth;
            double h = PerfChartCanvas.ActualHeight;
            if (w <= 1 || h <= 1) return;
            _chartLastW = w;
            _chartLastH = h;

            BuildPoints(_chartCpu, w, h, _ptsCpu);
            BuildPoints(_chartGpu, w, h, _ptsGpu);
            ChartLineCpu.Points = _ptsCpu;
            ChartLineGpu.Points = _ptsGpu;
        }

        /// <summary>把百分比环形队列 → 像素 Point 集合（X 按 60 段等分铺满画布宽度，Y 映射到上下各留 4px 安全区，固定 0-100%）。NaN 跳过 = 自然断线。</summary>
        private static void BuildPoints(Queue<double> queue, double w, double h, PointCollection pts)
        {
            pts.Clear();
            if (queue.Count < 2) return; // Polyline 要求至少 2 点才会画线段
            double totalSteps = ChartPoints - 1;   // 60 点 = 59 步，铺整条宽度；新点入队、旧点出队即向左滑动
            double stepX = w / Math.Max(1, totalSteps);
            const double topPad = 4, botPad = 4;
            double drawH = Math.Max(1, h - topPad - botPad);
            int i = 0;
            foreach (double v in queue)
            {
                double x = i * stepX;
                i++;
                if (double.IsNaN(v)) continue;
                double pct = (v < 0) ? 0 : (v > 100 ? 100 : v);
                double y = topPad + drawH * (1.0 - pct / 100.0); // 0% 最底，100% 最顶
                pts.Add(new Point(x, y));
            }
        }

        /// <summary>
        /// 读取物理内存总容量（字节）：Win32 GlobalMemoryStatusEx。
        /// 失败返回 0（调用方将自动显示 -- %）。
        /// out availBytes 同时输出当前可用物理内存；total 只在初始化取一次，avail 每 Tick 刷新。
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX { public uint dwLength; public uint dwMemoryLoad; public ulong ullTotalPhys; public ulong ullAvailPhys; public ulong ullTotalPageFile; public ulong ullAvailPageFile; public ulong ullTotalVirtual; public ulong ullAvailVirtual; public ulong ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
        private static long GetTotalPhysicalMemory(out long availBytes)
        {
            availBytes = 0;
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (!GlobalMemoryStatusEx(ref ms)) return 0;
            availBytes = unchecked((long)ms.ullAvailPhys);
            return unchecked((long)ms.ullTotalPhys);
        }
        private static long GetTotalPhysicalMemory() { long _; return GetTotalPhysicalMemory(out _); }
        private static long GetAvailablePhysicalMemory()
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (!GlobalMemoryStatusEx(ref ms)) return -1;
            return unchecked((long)ms.ullAvailPhys);
        }

        /// <summary>
        /// 读取 CPU/主板温度：优先 MSAcpi_ThermalZoneTemperature（Tenth×0.1 K 转换℃），
        /// 无管理员权限/WMI 缺失立即返回 null，不抛异常。
        /// </summary>
        private static double? ReadCpuTemperature()
        {
            try
            {
                using (var searcher = new System.Management.ManagementObjectSearcher(
                    @"\\.\root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                using (var collection = searcher.Get())
                {
                    foreach (System.Management.ManagementObject mo in collection)
                    {
                        var v = mo["CurrentTemperature"];
                        if (v == null) continue;
                        try
                        {
                            double tenths = Convert.ToDouble(v);
                            if (tenths <= 0) continue;
                            return tenths * 0.1 - 273.15; // 十分之一开尔文 → ℃
                        }
                        catch { continue; }
                    }
                }
            }
            catch { /* 权限不足 / WMI 类不存在 → 静默 */ }
            return null;
        }

        // ==================== 模态弹窗调度 ====================

        /// <summary>
        /// 显示模态弹窗：遮罩黑 50%，弹窗居中；同一时刻仅一个模态弹窗（蓝图 9.5）
        /// </summary>
        public Task<bool> ShowDialogAsync(IDialogContent dialog)
        {
            var tcs = new TaskCompletionSource<bool>();
            if (DialogOverlay.Visibility == Visibility.Visible)
            {
                tcs.TrySetResult(false); // 已有模态弹窗，拒绝叠加
                return tcs.Task;
            }

            void OnFinished(bool result)
            {
                dialog.Finished -= OnFinished;
                CloseDialog();
                tcs.TrySetResult(result);
            }
            dialog.Finished += OnFinished;

            DialogHost.Content = dialog;
            DialogOverlay.Visibility = Visibility.Visible;

            // 遮罩与弹窗 120ms 淡入（蓝图 9.5）
            var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
            DialogOverlay.BeginAnimation(OpacityProperty, anim);

            dialog.OnShown();
            DialogOverlay.Focus();
            return tcs.Task;
        }

        private void CloseDialog()
        {
            DialogHost.Content = null;
            DialogOverlay.Visibility = Visibility.Collapsed;
        }
    }
}
