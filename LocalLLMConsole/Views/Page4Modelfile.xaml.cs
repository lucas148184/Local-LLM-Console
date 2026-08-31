using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LocalLLMConsole.Helpers;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// 页面 4 Modelfile 可视化模型编辑器：
    /// - 五区块纵向（基础模型 / 模式切换 / 小白表单 / 代码编辑 / 构建与日志）
    /// - 表单↔源码双向转换（表单→源码覆盖；源码→表单解析失败保留源码仍切换，低风险 A 项）
    /// - 推理参数与页面 1 双向同步（裁决 4）
    /// - 构建流式日志、成功自动刷新全局模型列表、模板保存/导入
    /// </summary>
    public partial class Page4Modelfile : UserControl, IAppPage
    {
        private bool _syncing;              // 参数回写抑制
        private bool _building;
        private CancellationTokenSource _buildCts;
        private bool _logAutoFollow = true;
        private bool _switchingMode;

        public Page4Modelfile()
        {
            InitializeComponent();
            LogDoc.Foreground = (Brush)FindResource("BrushText2");

            // 共享参数回填（source 为本页时跳过，防循环）
            AppServices.Parameters.ParametersChanged += OnParametersChanged;
            _syncing = true;
            TxtTemperature.Text = AppServices.Parameters.Temperature.ToString("0.##");
            TxtMaxTokens.Text = AppServices.Parameters.MaxTokens.ToString();
            TxtContext.Text = AppServices.Parameters.ContextWindow.ToString();
            _syncing = false;

            TxtTemperature.LostFocus += (s, e) => ValidateParam(TxtTemperature, ErrTemperature, 0, 1, true);
            TxtMaxTokens.LostFocus += (s, e) => ValidateParam(TxtMaxTokens, ErrMaxTokens, 256, 8192, false);
            TxtContext.LostFocus += (s, e) => ValidateParam(TxtContext, ErrContext, 1024, 32768, false);

            // 输入限制：数字与小数点（Temp 最多 2 位小数；整数项仅数字）
            TxtTemperature.PreviewTextInput += (s, e) => e.Handled = !IsNumericInput(TxtTemperature, e.Text, allowDecimal: true);
            TxtMaxTokens.PreviewTextInput += (s, e) => e.Handled = !IsNumericInput(TxtMaxTokens, e.Text, allowDecimal: false);
            TxtContext.PreviewTextInput += (s, e) => e.Handled = !IsNumericInput(TxtContext, e.Text, allowDecimal: false);

            // 构建成功等场景的模型列表刷新广播
            AppServices.ModelListChanged += OnSharedModelListChanged;

            // 共享模型列表若已有数据（页面 1 先加载），直接应用
            if (AppServices.SharedModelList.Count > 0)
                ApplyModels(AppServices.SharedModelList);

            UpdateButtonsState();
        }

        public void OnNavigatedTo() { }

        // ==================== 区块 ①：基础模型 ====================

        private void ApplyModels(List<string> models)
        {
            var previous = CmbBaseModel.SelectedItem as string;
            CmbBaseModel.ItemsSource = models;
            if (models.Count == 0)
            {
                CmbBaseModel.IsEnabled = false;
                CmbBaseModel.SelectedItem = null;
                ShowPlaceholder("暂无可用模型");
            }
            else
            {
                CmbBaseModel.IsEnabled = true;
                HidePlaceholder();
                var target = models.Contains(previous) ? previous : models[0];
                CmbBaseModel.SelectedItem = target;
            }
            UpdateButtonsState();
        }

        private void ShowPlaceholder(string text)
        {
            CmbPlaceholder.Text = text;
            CmbPlaceholder.Visibility = Visibility.Visible;
        }

        private void HidePlaceholder() => CmbPlaceholder.Visibility = Visibility.Collapsed;

        private void CmbBaseModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateButtonsState();
        }

        private void OnSharedModelListChanged()
        {
            if (!_building && AppServices.SharedModelList.Count > 0)
                ApplyModels(AppServices.SharedModelList);
        }

        private void UpdateButtonsState()
        {
            bool hasModel = CmbBaseModel.SelectedItem != null;
            BtnExport.IsEnabled = hasModel;
            BtnBuild.IsEnabled = hasModel && !_building;
        }

        // ==================== 区块 ②：模式切换 ====================

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (_switchingMode || FormSection == null) return;
            SwitchMode(RbSourceMode.IsChecked == true);
        }

        /// <summary>切换模式：表单→源码按表单生成覆盖；源码→表单解析失败保留源码仍切换（低风险 A/D 项）</summary>
        private void SwitchMode(bool toSource)
        {
            _switchingMode = true;
            try
            {
                if (toSource)
                {
                    // 表单 → 源码：程序化生成，覆盖不确认
                    CodeEditor.Text = GenerateModelfile();
                    FormSection.Visibility = Visibility.Collapsed;
                    SourceSection.Visibility = Visibility.Visible;
                }
                else
                {
                    // 源码 → 表单：尝试解析回填；失败不回填、保留源码、日志提示、仍切换
                    if (TryParseModelfile(CodeEditor.Text, out var parsed))
                    {
                        // Modelfile 源码不含新模型名，保留表单当前值
                        TxtSystem.Text = parsed.System ?? "";
                        TxtTemplate.Text = parsed.Template ?? "";
                        TxtLora.Text = parsed.Lora ?? "";
                        if (parsed.Temperature.HasValue || parsed.MaxTokens.HasValue || parsed.ContextWindow.HasValue)
                        {
                            AppServices.Parameters.SetFrom(this,
                                parsed.Temperature, parsed.MaxTokens, parsed.ContextWindow);
                            AppServices.PersistParameters();
                        }
                    }
                    else
                    {
                        AppendLog("源码无法自动解析为表单，已保留源码内容", LogLevel.Info);
                    }
                    SourceSection.Visibility = Visibility.Collapsed;
                    FormSection.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                _switchingMode = false;
            }
        }

        // ==================== 区块 ③：参数双向同步 ====================

        private void OnParametersChanged(object source)
        {
            if (source == this) return;
            _syncing = true;
            // 步长不吸附：如实显示精确值（如 3000）
            TxtTemperature.Text = AppServices.Parameters.Temperature.ToString("0.##");
            TxtMaxTokens.Text = AppServices.Parameters.MaxTokens.ToString();
            TxtContext.Text = AppServices.Parameters.ContextWindow.ToString();
            _syncing = false;
        }

        private static bool IsNumericInput(TextBox box, string text, bool allowDecimal)
        {
            foreach (var c in text)
            {
                if (char.IsDigit(c)) continue;
                if (allowDecimal && c == '.' && !box.Text.Contains(".")) continue;
                return false;
            }
            return true;
        }

        /// <summary>
        /// 失焦校验（蓝图 4.4 / 7.3）：留空回退最后合法值；越界红框+提示+回退；
        /// 合法则写入共享参数（步长不吸附，保留精确值）
        /// </summary>
        private void ValidateParam(TextBox box, TextBlock err, double min, double max, bool isDecimal)
        {
            var text = box.Text?.Trim() ?? "";

            if (string.IsNullOrEmpty(text))
            {
                // 清空失焦 → 自动回退为修改前的最后一个合法值
                box.Text = GetLastValidText(box);
                err.Visibility = Visibility.Collapsed;
                UIHelper.SetHasError(box, false);
                return;
            }

            bool valid;
            if (isDecimal)
            {
                valid = double.TryParse(text, out var d) && d >= min && d <= max;
            }
            else
            {
                valid = int.TryParse(text, out var i) && i >= min && i <= max;
            }

            if (!valid)
            {
                // 越界 → 边框转红 + 提示 + 回退
                err.Visibility = Visibility.Visible;
                UIHelper.SetHasError(box, true);
                box.Text = GetLastValidText(box);
                return;
            }

            err.Visibility = Visibility.Collapsed;
            UIHelper.SetHasError(box, false);

            if (_syncing) return;
            if (box == TxtTemperature && double.TryParse(text, out var t))
            {
                AppServices.Parameters.SetFrom(this, temperature: t);
                AppServices.PersistParameters();
            }
            else if (box == TxtMaxTokens && int.TryParse(text, out var m))
            {
                AppServices.Parameters.SetFrom(this, maxTokens: m);
                AppServices.PersistParameters();
            }
            else if (box == TxtContext && int.TryParse(text, out var c))
            {
                AppServices.Parameters.SetFrom(this, contextWindow: c);
                AppServices.PersistParameters();
            }
        }

        private string GetLastValidText(TextBox box)
        {
            if (box == TxtTemperature) return AppServices.Parameters.Temperature.ToString("0.##");
            if (box == TxtMaxTokens) return AppServices.Parameters.MaxTokens.ToString();
            return AppServices.Parameters.ContextWindow.ToString();
        }

        // ==================== Modelfile 生成与解析 ====================

        /// <summary>按当前表单 + 共享参数生成 Modelfile 源码</summary>
        private string GenerateModelfile()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"FROM {CmbBaseModel.SelectedItem}");
            sb.AppendLine($"PARAMETER temperature {AppServices.Parameters.Temperature.ToString("0.##")}");
            sb.AppendLine($"PARAMETER num_predict {AppServices.Parameters.MaxTokens}");
            sb.AppendLine($"PARAMETER num_ctx {AppServices.Parameters.ContextWindow}");
            var sys = TxtSystem.Text?.Trim() ?? "";
            if (sys.Length > 0)
                sb.AppendLine($"SYSTEM \"\"\"{sys}\"\"\"");
            var tpl = TxtTemplate.Text?.Trim() ?? "";
            if (tpl.Length > 0)
                sb.AppendLine($"TEMPLATE \"\"\"{tpl}\"\"\"");
            var lora = TxtLora.Text?.Trim() ?? "";
            if (lora.Length > 0)
                sb.AppendLine($"ADAPTER {lora}");
            return sb.ToString().TrimEnd();
        }

        private class ParsedModelfile
        {
            public string System;
            public string Template;
            public string Lora;
            public double? Temperature;
            public int? MaxTokens;
            public int? ContextWindow;
        }

        /// <summary>解析 Modelfile 源码回填表单（必须含有效 FROM 行）</summary>
        private bool TryParseModelfile(string source, out ParsedModelfile parsed)
        {
            parsed = new ParsedModelfile();
            if (string.IsNullOrWhiteSpace(source)) return false;

            var lines = source.Replace("\r\n", "\n").Split('\n');
            bool hasFrom = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var upper = line.ToUpperInvariant();

                if (upper.StartsWith("FROM ") && !hasFrom)
                {
                    hasFrom = true;
                }
                else if (upper.StartsWith("PARAMETER "))
                {
                    var rest = line.Substring("PARAMETER ".Length).Trim();
                    int sp = rest.IndexOf(' ');
                    if (sp <= 0) continue;
                    var key = rest.Substring(0, sp).Trim().ToLowerInvariant();
                    var val = rest.Substring(sp + 1).Trim();
                    try
                    {
                        if (key == "temperature" && double.TryParse(val, out var t)) parsed.Temperature = t;
                        else if (key == "num_predict" && int.TryParse(val, out var m)) parsed.MaxTokens = m;
                        else if (key == "num_ctx" && int.TryParse(val, out var c)) parsed.ContextWindow = c;
                    }
                    catch { }
                }
                else if (upper.StartsWith("SYSTEM ") || upper.StartsWith("TEMPLATE ") || upper.StartsWith("ADAPTER "))
                {
                    var key = line.Substring(0, line.IndexOf(' ')).Trim();
                    var rest = line.Substring(line.IndexOf(' ') + 1).Trim();
                    string content;
                    if (rest.StartsWith("\"\"\""))
                    {
                        // 三引号多行块
                        var body = rest.Substring(3);
                        var sb = new StringBuilder(body);
                        int j = i;
                        while (j < lines.Length && !sb.ToString().EndsWith("\"\"\""))
                        {
                            j++;
                            if (j >= lines.Length) return false; // 未闭合 → 解析失败
                            sb.Append("\n").Append(lines[j]);
                        }
                        content = sb.ToString(0, sb.Length - 3);
                        i = j;
                    }
                    else
                    {
                        content = rest;
                    }
                    if (key == "SYSTEM") parsed.System = content;
                    else if (key == "TEMPLATE") parsed.Template = content;
                    else if (key == "ADAPTER") parsed.Lora = content;
                }
                // 其他未知指令忽略
            }
            return hasFrom;
        }

        // ==================== 区块 ⑤：导出 / 构建 / 模板 ====================

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            // 另存为对话框；默认文件名「{基础模型名}.Modelfile」；不带扩展名；取消静默（裁决 15a）
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"{CmbBaseModel.SelectedItem}.Modelfile",
                InitialDirectory = AppServices.ExeDir,
                Filter = "所有文件 (*.*)|*.*",
                AddExtension = false
            };
            if (dlg.ShowDialog() != true) return;

            try
            {
                var content = (RbSourceMode.IsChecked == true) ? CodeEditor.Text : GenerateModelfile();
                System.IO.File.WriteAllText(dlg.FileName, content, Encoding.UTF8);
                AppendLog($"已导出 Modelfile 源码：{System.IO.Path.GetFileName(dlg.FileName)}", LogLevel.Info);
            }
            catch (Exception ex)
            {
                AppendLog("导出失败：" + ex.Message, LogLevel.Error);
            }
        }

        private async void BtnBuild_Click(object sender, RoutedEventArgs e)
        {
            if (_building || CmbBaseModel.SelectedItem == null) return;

            bool formMode = RbFormMode.IsChecked == true;
            if (formMode && string.IsNullOrWhiteSpace(TxtNewModelName.Text))
            {
                AppendLog("构建失败：新模型名称不能为空", LogLevel.Error);
                return;
            }

            var modelName = formMode ? TxtNewModelName.Text.Trim() : "";
            var modelfile = formMode ? GenerateModelfile() : CodeEditor.Text;

            _building = true;
            BtnBuild.IsEnabled = false;
            BtnBuild.Content = "构建中…";
            SetEditorControlsEnabled(false);
            _buildCts = new CancellationTokenSource();

            AppendLog($"开始构建模型 {modelName} …", LogLevel.Info);

            try
            {
                await AppServices.Ollama.CreateModelAsync(
                    modelName, modelfile,
                    status => Dispatcher.BeginInvoke(new Action(() => AppendLog(status, LogLevel.Info))),
                    _buildCts.Token);

                AppendLog($"构建成功：{modelName}", LogLevel.Success);

                // 构建成功：自动刷新全局模型列表（页面 1 / 页面 4 / 状态栏同步，蓝图 7.5）
                try
                {
                    var models = await AppServices.Ollama.GetModelsAsync();
                    AppServices.PublishModelList(models);
                }
                catch { /* 刷新失败不阻断成功流程 */ }
            }
            catch (OperationCanceledException)
            {
                AppendLog("构建已取消", LogLevel.Info);
            }
            catch (Exception ex)
            {
                AppendLog("构建失败：" + ex.Message, LogLevel.Error);
            }
            finally
            {
                _building = false;
                _buildCts = null;
                BtnBuild.Content = "构建自定义模型";
                SetEditorControlsEnabled(true);
                UpdateButtonsState();
            }
        }

        /// <summary>构建中：区块 ①②③④ 全部输入控件禁用（蓝图 7.5）</summary>
        private void SetEditorControlsEnabled(bool enabled)
        {
            CmbBaseModel.IsEnabled = enabled && AppServices.SharedModelList.Count > 0;
            RbFormMode.IsEnabled = enabled;
            RbSourceMode.IsEnabled = enabled;
            foreach (var tb in FindVisualChildren<TextBox>(FormSection)) tb.IsEnabled = enabled;
            CodeEditor.IsEnabled = enabled;
            BtnExport.IsEnabled = enabled && CmbBaseModel.SelectedItem != null;
            BtnSaveTpl.IsEnabled = enabled;
            BtnImportTpl.IsEnabled = enabled;
        }

        private void BtnSaveTpl_Click(object sender, RoutedEventArgs e)
        {
            var isForm = RbFormMode.IsChecked == true;
            var name = isForm ? TxtNewModelName.Text?.Trim() : (CmbBaseModel.SelectedItem as string);
            if (string.IsNullOrEmpty(name))
            {
                AppendLog("模板保存失败：缺少模板名称", LogLevel.Error);
                return;
            }
            var tpl = new Models.ModelfileTemplate
            {
                Name = name,
                BaseModel = CmbBaseModel.SelectedItem as string ?? "",
                Mode = isForm ? "form" : "source",
                NewModelName = TxtNewModelName.Text?.Trim() ?? "",
                SystemPrompt = TxtSystem.Text ?? "",
                ChatTemplate = TxtTemplate.Text ?? "",
                LoraPath = TxtLora.Text?.Trim() ?? "",
                Temperature = AppServices.Parameters.Temperature,
                MaxTokens = AppServices.Parameters.MaxTokens,
                ContextWindow = AppServices.Parameters.ContextWindow,
                Source = isForm ? "" : CodeEditor.Text
            };
            if (AppServices.Templates.Save(tpl))
                AppendLog($"模板已保存：{name}", LogLevel.Info); // 同名直接覆盖不确认（裁决 15b）
            else
                AppendLog("模板保存失败：写入文件出错", LogLevel.Error);
        }

        private void BtnImportTpl_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                InitialDirectory = AppServices.ExeDir,
                Filter = "模板文件 (*.json)|*.json|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return; // 用户取消：无任何变化不写日志

            try
            {
                var json = System.IO.File.ReadAllText(dlg.FileName);
                var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var tpl = System.Text.Json.JsonSerializer.Deserialize<Models.ModelfileTemplate>(json, opts);
                if (tpl == null) throw new InvalidOperationException("模板内容无效");

                bool isForm = RbFormMode.IsChecked == true;
                if (isForm && tpl.Mode == "form")
                {
                    TxtNewModelName.Text = tpl.NewModelName;
                    TxtSystem.Text = tpl.SystemPrompt;
                    TxtTemplate.Text = tpl.ChatTemplate;
                    TxtLora.Text = tpl.LoraPath;
                }
                else if (!isForm && tpl.Mode == "source")
                {
                    CodeEditor.Text = tpl.Source;
                }
                else if (tpl.Mode == "source")
                {
                    CodeEditor.Text = tpl.Source;
                }
                else
                {
                    TxtNewModelName.Text = tpl.NewModelName;
                    TxtSystem.Text = tpl.SystemPrompt;
                    TxtTemplate.Text = tpl.ChatTemplate;
                    TxtLora.Text = tpl.LoraPath;
                }

                // 基础模型回填（若当前列表中存在）
                if (!string.IsNullOrEmpty(tpl.BaseModel) && CmbBaseModel.ItemsSource is IEnumerable<string> list && list.Contains(tpl.BaseModel))
                    CmbBaseModel.SelectedItem = tpl.BaseModel;

                AppendLog($"模板已导入：{tpl.Name}", LogLevel.Info);
            }
            catch (Exception ex)
            {
                AppendLog("模板导入失败：" + ex.Message, LogLevel.Error);
            }
        }

        // ==================== 日志窗口 ====================

        private enum LogLevel { Info, Success, Error }

        /// <summary>日志行 [HH:mm:ss] 正文：信息 #8E8E93 / 成功 #30D158 / 错误 #FF453A（无第四色）</summary>
        private void AppendLog(string message, LogLevel level)
        {
            var color = level switch
            {
                LogLevel.Success => FindResource("BrushGreen") as Brush,
                LogLevel.Error => FindResource("BrushRed") as Brush,
                _ => FindResource("BrushText2") as Brush
            };
            var p = new Paragraph(new Run($"[{DateTime.Now:HH:mm:ss}] {message}"))
            {
                Margin = new Thickness(0),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 12,
                LineHeight = 18,
                Foreground = color
            };
            LogDoc.Blocks.Add(p);
            if (_logAutoFollow) LogBox.ScrollToEnd();
        }

        private void LogBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            double dist = e.ExtentHeight - (e.VerticalOffset + e.ViewportHeight);
            _logAutoFollow = dist <= 4; // 上滚暂停跟随，回底恢复
        }

        // ==================== 辅助 ====================

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed) yield return typed;
                foreach (var sub in FindVisualChildren<T>(child))
                    yield return sub;
            }
        }
    }
}
