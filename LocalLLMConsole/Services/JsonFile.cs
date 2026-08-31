using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace LocalLLMConsole.Services
{
    /// <summary>
    /// JSON 文件读写工具：全部数据仅落 ./data 目录
    /// </summary>
    public static class JsonFile
    {
        private static readonly JsonSerializerOptions _options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };

        public static T Load<T>(string path) where T : new()
        {
            try
            {
                if (!File.Exists(path)) return new T();
                var json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return new T();
                return JsonSerializer.Deserialize<T>(json, _options) ?? new T();
            }
            catch
            {
                // 文件损坏时按空数据初始化，不报错不弹窗（蓝图第十章通用规则 4）
                return new T();
            }
        }

        public static void Save<T>(string path, T data)
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(data, _options));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch
            {
                // 写入失败不弹窗打断用户，界面保持可用（蓝图 11.2-B 口径）
            }
        }
    }

    /// <summary>
    /// 全局设置存储：./data/settings.json
    /// </summary>
    public class SettingsStore
    {
        private readonly string _path;
        private Models.AppSettings _data;

        public SettingsStore(string dataDir)
        {
            _path = Path.Combine(dataDir, "settings.json");
            _data = JsonFile.Load<Models.AppSettings>(_path);
        }

        public Models.AppSettings Data => _data;

        public void Save() => JsonFile.Save(_path, _data);
    }
}
