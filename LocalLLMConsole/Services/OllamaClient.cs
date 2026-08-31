using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LocalLLMConsole.Models;

namespace LocalLLMConsole.Services
{
    /// <summary>
    /// Ollama HTTP 客户端：仅访问 127.0.0.1:11434
    /// 接口：GET /api/tags（列表与检测）、POST /api/chat（流式聊天）、POST /api/create（流式构建）
    /// </summary>
    public class OllamaClient
    {
        private static readonly HttpClient Http = new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:11434"),
            Timeout = Timeout.InfiniteTimeSpan // 流式请求耗时不可预估，用 CancellationToken 控制
        };

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        /// <summary>服务检测：连接成功返回 true（3 秒超时）</summary>
        public async Task<bool> CheckServiceAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var resp = await Http.GetAsync("/api/tags", cts.Token).ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>获取已下载完成的全部模型名列表（仅模型名，无附加信息）</summary>
        public async Task<List<string>> GetModelsAsync()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var resp = await Http.GetAsync("/api/tags", cts.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var names = new List<string>();
            if (doc.RootElement.TryGetProperty("models", out var arr))
            {
                foreach (var m in arr.EnumerateArray())
                {
                    if (m.TryGetProperty("name", out var n))
                    {
                        var name = n.GetString();
                        if (!string.IsNullOrEmpty(name)) names.Add(name);
                    }
                }
            }
            return names;
        }

        /// <summary>
        /// 流式聊天：严格 Ollama SSE/NDJSON 流式协议（stream:true）。
        /// 使用 HttpRequestMessage + HttpClient.SendAsync(..., HttpCompletionOption.ResponseHeadersRead, ct)：
        /// 响应头一返回立刻打开原始流 ReadAsStreamAsync()，分块逐字符读取 SSE 数据流，边接收边解析增量文本，
        /// 绝不等待请求全部结束；JSON 解析与流读取全程在后台 Task 完成（ConfigureAwait(false)），UI 主线程零解析。
        /// 请求带 no-cache，禁用 HttpClient 响应缓存；结束或取消（停止生成）时返回。
        /// </summary>
        public async Task ChatStreamAsync(
            string model, IReadOnlyList<ChatMessage> history,
            double temperature, int numPredict, int numCtx,
            Action<string> onDelta, CancellationToken ct)
        {
            // payload 必须严格携带 stream:true
            var body = new
            {
                model,
                messages = history,
                stream = true,
                options = new { temperature, num_predict = numPredict, num_ctx = numCtx }
            };
            var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            var req = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
            {
                Content = content
            };
            // 禁用响应缓存，避免拿到旧内容
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            req.Headers.TryAddWithoutValidation("Pragma", "no-cache");
            req.Headers.TryAddWithoutValidation("Accept", "text/event-stream");

            // ResponseHeadersRead：响应头一返回即继续，不等待整个响应体
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            Debug.WriteLine($"[OLLAMA] stream opened at {DateTime.Now:HH:mm:ss.fff}");

            // 分块读取原始流（4KB），逐字符攒行：遇 '\n' 即为一条完整 NDJSON 事件 → 后台解析回调
            var buffer = new byte[4096];
            var chars = new char[4096];
            var decoder = Encoding.UTF8.GetDecoder();
            var pending = new StringBuilder(512); // 行缓冲
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
            {
                int charCount = decoder.GetChars(buffer, 0, read, chars, 0);
                for (int i = 0; i < charCount; i++)
                {
                    char c = chars[i];
                    if (c == '\n')
                    {
                        ProcessChatLine(pending.ToString(), onDelta);
                        pending.Clear();
                    }
                    else
                    {
                        pending.Append(c);
                    }
                }
                ct.ThrowIfCancellationRequested();
            }
            // 末尾无换行的最后一行（兜底）
            if (pending.Length > 0)
                ProcessChatLine(pending.ToString(), onDelta);
        }

        /// <summary>
        /// 后台线程解析单条 NDJSON 事件：error 抛异常；message.content 增量回调 onDelta。JSON 解析仅在此（后台线程）执行。
        /// </summary>
        private void ProcessChatLine(string line, Action<string> onDelta)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
                throw new InvalidOperationException(err.GetString() ?? "服务返回错误");
            if (root.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var c))
            {
                var piece = c.GetString();
                if (!string.IsNullOrEmpty(piece))
                {
                    Debug.WriteLine($"[OLLAMA] delta '{piece}' at {DateTime.Now:HH:mm:ss.fff}");
                    onDelta?.Invoke(piece);
                }
            }
        }

        /// <summary>
        /// 流式构建模型：/api/create 逐行 status 写日志，error 行抛异常
        /// </summary>
        public async Task CreateModelAsync(
            string modelName, string modelfile,
            Action<string> onLine, CancellationToken ct)
        {
            // 同时携带 name（旧版）与 model（新版）字段，最大兼容
            var body = new Dictionary<string, object>
            {
                ["name"] = modelName,
                ["model"] = modelName,
                ["modelfile"] = modelfile,
                ["stream"] = true
            };
            var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync("/api/create", content, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (!reader.EndOfStream)
            {
                ct.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err))
                    throw new InvalidOperationException(err.GetString() ?? "构建失败");
                if (root.TryGetProperty("status", out var st))
                {
                    var s = st.GetString();
                    if (!string.IsNullOrEmpty(s)) onLine?.Invoke(s);
                }
                if (root.TryGetProperty("done", out var done) && done.GetBoolean()) break;
            }
        }
    }
}
