using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using LocalLLMConsole.Services;

namespace LocalLLMConsole
{
    /// <summary>
    /// 全局共享推理参数（裁决 4：双向同步）。
    /// Temperature / MaxTokens / ContextWindow 全局仅一份值；
    /// 任何一端修改后调用 NotifyChanged(source) 广播，各订阅端以 source 判断是否回写，防止循环。
    /// </summary>
    public class SharedParameters
    {
        public double Temperature { get; private set; } = 0.70;
        public int MaxTokens { get; private set; } = 2048;
        public int ContextWindow { get; private set; } = 4096;

        /// <summary>参数变更广播事件：source 为发起方（页面或控件），订阅者跳过自身</summary>
        public event Action<object> ParametersChanged;

        public void SetFrom(object source, double? temperature = null, int? maxTokens = null, int? contextWindow = null)
        {
            bool changed = false;
            if (temperature.HasValue && Math.Abs(temperature.Value - Temperature) > 1e-9) { Temperature = temperature.Value; changed = true; }
            if (maxTokens.HasValue && maxTokens.Value != MaxTokens) { MaxTokens = maxTokens.Value; changed = true; }
            if (contextWindow.HasValue && contextWindow.Value != ContextWindow) { ContextWindow = contextWindow.Value; changed = true; }
            if (changed) NotifyChanged(source);
        }

        public void NotifyChanged(object source) => ParametersChanged?.Invoke(source);
    }

    /// <summary>
    /// 全局服务容器：数据目录 ./data、四个 Store、Ollama 客户端、共享参数、共享模型列表
    /// </summary>
    public static class AppServices
    {
        public static string ExeDir { get; private set; }
        public static string DataDir { get; private set; }

        public static SettingsStore Settings { get; private set; }
        public static SessionStore Sessions { get; private set; }
        public static PromptStore Prompts { get; private set; }
        public static TemplateStore Templates { get; private set; }
        public static OllamaClient Ollama { get; private set; }
        public static SharedParameters Parameters { get; private set; }

        /// <summary>共享模型列表缓存（页面 1 与页面 4 下拉同源共享刷新结果）</summary>
        public static List<string> SharedModelList { get; private set; } = new List<string>();
        public static event Action ModelListChanged;

        /// <summary>Ollama 服务连接状态全局缓存（null=检测中；页面 1 检测后更新）</summary>
        public static bool? ServiceConnected { get; set; }

        /// <summary>内部诊断日志（写入失败等场景记录，不弹窗，蓝图 11.2-B）</summary>
        public static event Action<string> InternalLog;

        public static void Init()
        {
            ExeDir = AppDomain.CurrentDomain.BaseDirectory;
            DataDir = Path.Combine(ExeDir, "data");
            if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);

            Settings = new SettingsStore(DataDir);
            Sessions = new SessionStore(DataDir);
            Prompts = new PromptStore(DataDir);
            Templates = new TemplateStore(DataDir);
            Ollama = new OllamaClient();
            Parameters = new SharedParameters();
            Parameters.SetFrom(null, Settings.Data.Temperature, Settings.Data.MaxTokens, Settings.Data.ContextWindow);
        }

        /// <summary>模型列表刷新后广播（页面 1 刷新、构建成功触发）</summary>
        public static void PublishModelList(List<string> models)
        {
            SharedModelList = models ?? new List<string>();
            ModelListChanged?.Invoke();
        }

        public static void LogInternal(string message)
        {
            InternalLog?.Invoke($"[{DateTime.Now:HH:mm:ss}] {message}");
            try
            {
                File.AppendAllText(Path.Combine(DataDir, "internal.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { /* 日志写失败静默 */ }
        }

        /// <summary>参数变更后立即持久化到 settings.json（裁决 4 / 4.3）</summary>
        public static void PersistParameters()
        {
            Settings.Data.Temperature = Parameters.Temperature;
            Settings.Data.MaxTokens = Parameters.MaxTokens;
            Settings.Data.ContextWindow = Parameters.ContextWindow;
            Settings.Save();
        }

        public static void PersistSelectedModel()
        {
            Settings.Save();
        }
    }
}
