using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LocalLLMConsole.Models
{
    /// <summary>
    /// 全局设置（settings.json）：推理参数 + 选中模型 + 托盘提示标记
    /// </summary>
    public class AppSettings
    {
        public double Temperature { get; set; } = 0.70;
        public int MaxTokens { get; set; } = 2048;
        public int ContextWindow { get; set; } = 4096;
        public string SelectedModel { get; set; } = "";
        public bool TrayTipShown { get; set; } = false;
    }

    /// <summary>
    /// 聊天消息
    /// </summary>
    public class ChatMessage
    {
        public string Role { get; set; } = "user";   // user / assistant / system
        public string Content { get; set; } = "";

        public ChatMessage() { }

        public ChatMessage(string role, string content)
        {
            Role = role;
            Content = content;
        }
    }

    /// <summary>
    /// 聊天会话（元数据 + 消息集合）
    /// </summary>
    public class ChatSession
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "新建会话";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public List<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    }

    /// <summary>
    /// 自定义快捷指令（prompts.json）
    /// </summary>
    public class PromptCommand
    {
        public string Name { get; set; } = "";
        public string Prompt { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// Modelfile 模板（modelfiles.json）
    /// </summary>
    public class ModelfileTemplate
    {
        public string Name { get; set; } = "";          // 模板名（新模型名称）
        public string BaseModel { get; set; } = "";     // 基础模型
        public string Mode { get; set; } = "form";      // form / source
        public string NewModelName { get; set; } = "";
        public string SystemPrompt { get; set; } = "";
        public string ChatTemplate { get; set; } = "";
        public string LoraPath { get; set; } = "";
        public double Temperature { get; set; } = 0.70;
        public int MaxTokens { get; set; } = 2048;
        public int ContextWindow { get; set; } = 4096;
        public string Source { get; set; } = "";        // 源码模式完整文本
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
