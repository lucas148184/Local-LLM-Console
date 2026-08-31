using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LocalLLMConsole.Helpers;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// 页面 1 模型控制面板：
    /// - 服务检测（启动一次 + 每 30 秒轮询 + 切回页面 1 立即检测，失败不弹窗）
    /// - 本地模型列表（下拉三态、默认选中记忆、刷新「刷新中…」）
    /// - 全局推理参数三滑块（与页面 4 双向同步，步长吸附，松开持久化）
    /// </summary>
    public partial class Page1ModelPanel : UserControl, IAppPage
    {
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _persistTimer;
        private bool _checking;
        private bool? _lastConnected;
        private bool _listLoading;
        private bool _syncing;          // 双向同步回写抑制

        public Page1ModelPanel()
        {
            InitializeComponent();

            // 30 秒静默轮询（裁决 6）
            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _pollTimer.Tick += (s, e) => _ = CheckServiceAsync(false);
            _pollTimer.Start();

            // 参数持久化防抖（拖动结束/点击跳点后 600ms 写盘）
            _persistTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _persistTimer.Tick += (s, e) =>
            {
                _persistTimer.Stop();
                SnapSliders();
                AppServices.Parameters.SetFrom(this,
                    SldTemperature.Value, (int)Math.Round(SldMaxTokens.Value), (int)Math.Round(SldContext.Value));
                AppServices.PersistParameters();
            };

            // 双向同步：订阅共享参数广播（source 为本页时跳过，防循环）
            AppServices.Parameters.ParametersChanged += OnParametersChanged;

            // 构建成功等场景模型列表刷新广播
            AppServices.ModelListChanged += OnSharedModelListChanged;

            // 拖动结束立即持久化（蓝图 4.3：松开鼠标后写入）
            SldTemperature.AddHandler(Thumb.DragCompletedEvent, new RoutedEventHandler((s, e) => SchedulePersist()));
            SldMaxTokens.AddHandler(Thumb.DragCompletedEvent, new RoutedEventHandler((s, e) => SchedulePersist()));
            SldContext.AddHandler(Thumb.DragCompletedEvent, new RoutedEventHandler((s, e) => SchedulePersist()));

            // 初始滑块值 = 全局共享值
            _syncing = true;
            SldTemperature.Value = AppServices.Parameters.Temperature;
            SldMaxTokens.Value = AppServices.Parameters.MaxTokens;
            SldContext.Value = AppServices.Parameters.ContextWindow;
            _syncing = false;
            UpdateParamDisplays();

            // 设置默认选中模型展示
            var saved = AppServices.Settings.Data.SelectedModel;
            UpdateCurrentModelText(saved);
            MainWindow.Current?.UpdateCurrentModel(string.IsNullOrEmpty(saved) ? null : saved);

            _ = CheckServiceAsync(true); // 启动首次检测
        }

        public void OnNavigatedTo()
        {
            _ = CheckServiceAsync(false); // 切回页面 1 立即检测
        }

        // ==================== 卡片 1：服务状态 ====================

        private async Task CheckServiceAsync(bool withModelList)
        {
            if (_checking) return;
            _checking = true;

            try
            {
                if (_lastConnected != true)
                    SetServiceState(null);

                var connected = await AppServices.Ollama.CheckServiceAsync().ConfigureAwait(true);
                _lastConnected = connected;
                SetServiceState(connected);

                if (connected && withModelList)
                    await LoadModelsAsync().ConfigureAwait(true);
            }
            finally
            {
                _checking = false;
            }
        }

        private void SetServiceState(bool? connected)
        {
            AppServices.ServiceConnected = connected;
            MainWindow.Current?.UpdateServiceStatus(connected);
            if (connected == null)
            {
                ServiceLight.Fill = (System.Windows.Media.Brush)FindResource("BrushText2");
                ServiceText.Text = "正在检测 Ollama 服务…";
                ServiceText.Foreground = (System.Windows.Media.Brush)FindResource("BrushText2");
                BtnDownload.Visibility = Visibility.Collapsed; // 检测中隐藏不占位
            }
            else if (connected == true)
            {
                ServiceLight.Fill = (System.Windows.Media.Brush)FindResource("BrushGreen");
                ServiceText.Text = "Ollama 服务运行正常（127.0.0.1:11434）";
                ServiceText.Foreground = (System.Windows.Media.Brush)FindResource("BrushText");
                BtnDownload.Visibility = Visibility.Collapsed; // 正常时隐藏且不占位
            }
            else
            {
                ServiceLight.Fill = (System.Windows.Media.Brush)FindResource("BrushRed");
                ServiceText.Text = "未检测到 Ollama 服务，请先安装并启动 Ollama";
                ServiceText.Foreground = (System.Windows.Media.Brush)FindResource("BrushText");
                BtnDownload.Visibility = Visibility.Visible;   // 断开时显示
            }
        }

        private void BtnDownload_Click(object sender, RoutedEventArgs e)
        {
            // 打开系统默认浏览器访问官方下载页（裁决 11）；失败静默
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://ollama.com/download",
                    UseShellExecute = true
                });
            }
            catch { }
        }

        // ==================== 卡片 2：模型列表 ====================

        private async Task LoadModelsAsync()
        {
            if (_listLoading) return;
            _listLoading = true;
            BtnRefresh.IsEnabled = false;
            BtnRefresh.Content = "刷新中…";
            CmbModels.IsEnabled = false;
            CmbModels.SelectedItem = null;
            ShowComboPlaceholder("正在加载模型列表…");

            List<string> models = null;
            try
            {
                models = await AppServices.Ollama.GetModelsAsync().ConfigureAwait(true);
            }
            catch
            {
                models = null;
            }

            if (models != null)
            {
                AppServices.PublishModelList(models); // 广播给页面 4（同源共享）
                ApplyModels(models);
            }
            else
            {
                CmbModels.IsEnabled = false;
                CmbModels.SelectedItem = null;
                ShowComboPlaceholder("模型列表加载失败");
            }

            BtnRefresh.IsEnabled = true;
            BtnRefresh.Content = "刷新";
            _listLoading = false;
        }

        /// <summary>应用模型列表到下拉框（保持原选中项，不存在则回退第一项）</summary>
        private void ApplyModels(List<string> models)
        {
            var previous = CmbModels.SelectedItem as string
                           ?? AppServices.Settings.Data.SelectedModel;

            CmbModels.ItemsSource = models;
            if (models.Count == 0)
            {
                CmbModels.IsEnabled = false;
                CmbModels.SelectedItem = null;
                ShowComboPlaceholder("暂无可用模型");
                SelectModel(null);
                return;
            }

            CmbModels.IsEnabled = true;
            HideComboPlaceholder();
            var target = models.Contains(previous) ? previous : models[0];
            CmbModels.SelectedItem = target;
            SelectModel(target);
        }

        private void SelectModel(string model)
        {
            AppServices.Settings.Data.SelectedModel = model ?? "";
            AppServices.PersistSelectedModel();
            UpdateCurrentModelText(model);
            MainWindow.Current?.UpdateCurrentModel(model);
        }

        private void UpdateCurrentModelText(string model)
        {
            if (string.IsNullOrEmpty(model))
            {
                CurrentModelText.Text = "当前模型：未选择";
                CurrentModelText.Foreground = (System.Windows.Media.Brush)FindResource("BrushText2");
            }
            else
            {
                CurrentModelText.Text = $"当前模型：{model}";
                CurrentModelText.Foreground = (System.Windows.Media.Brush)FindResource("BrushText");
            }
        }

        private void CmbModels_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbModels.SelectedItem is string m)
                SelectModel(m);
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadModelsAsync();
        }

        private void ShowComboPlaceholder(string text)
        {
            CmbPlaceholder.Text = text;
            CmbPlaceholder.Visibility = Visibility.Visible;
        }

        private void HideComboPlaceholder()
        {
            CmbPlaceholder.Visibility = Visibility.Collapsed;
        }

        private void OnSharedModelListChanged()
        {
            // 构建成功等外部场景刷新本页下拉（保持选中）
            if (!_listLoading && AppServices.SharedModelList.Count > 0)
            {
                ApplyModels(AppServices.SharedModelList.ToList());
            }
        }

        // ==================== 卡片 3：推理参数（双向同步） ====================

        private void SldTemperature_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsLoaded) return;
            UpdateParamDisplays();
            if (_syncing) return;
            SchedulePersist();
            AppServices.Parameters.SetFrom(this, temperature: e.NewValue);
        }

        private void SldMaxTokens_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsLoaded) return;
            UpdateParamDisplays();
            if (_syncing) return;
            SchedulePersist();
            AppServices.Parameters.SetFrom(this, maxTokens: (int)Math.Round(e.NewValue));
        }

        private void SldContext_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsLoaded) return;
            UpdateParamDisplays();
            if (_syncing) return;
            SchedulePersist();
            AppServices.Parameters.SetFrom(this, contextWindow: (int)Math.Round(e.NewValue));
        }

        private void OnParametersChanged(object source)
        {
            if (source == this) return;
            _syncing = true;
            // 步长不吸附：滑块按精确值定位（WPF Slider 不吸附），数值如实显示
            SldTemperature.Value = AppServices.Parameters.Temperature;
            SldMaxTokens.Value = AppServices.Parameters.MaxTokens;
            SldContext.Value = AppServices.Parameters.ContextWindow;
            _syncing = false;
            UpdateParamDisplays();
        }

        private void SchedulePersist()
        {
            _persistTimer.Stop();
            _persistTimer.Start();
        }

        /// <summary>松开后按步长吸附（页面 1 滑块交互语义；页面 4 手输不吸附见 4.4）</summary>
        private void SnapSliders()
        {
            _syncing = true;
            SldTemperature.Value = Math.Round(SldTemperature.Value / 0.05) * 0.05;
            SldMaxTokens.Value = Math.Round(SldMaxTokens.Value / 256) * 256;
            SldContext.Value = Math.Round(SldContext.Value / 1024) * 1024;
            _syncing = false;
            UpdateParamDisplays();
        }

        private void UpdateParamDisplays()
        {
            TxtTemperature.Text = SldTemperature.Value.ToString("0.00");
            TxtMaxTokens.Text = ((int)Math.Round(SldMaxTokens.Value)).ToString();
            TxtContext.Text = ((int)Math.Round(SldContext.Value)).ToString();
        }
    }
}
