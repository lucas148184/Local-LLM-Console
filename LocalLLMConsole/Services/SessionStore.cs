using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LocalLLMConsole.Models;

namespace LocalLLMConsole.Services
{
    /// <summary>
    /// 会话存储：./data/sessions/ 每会话一文件 + index.json 记录顺序与标题
    /// 列表按创建时间倒序，位置创建后固定不跳位（裁决 13a）
    /// </summary>
    public class SessionStore
    {
        private class SessionIndexEntry
        {
            public string Id { get; set; } = "";
            public string Title { get; set; } = "";
            public DateTime CreatedAt { get; set; }
        }

        private readonly string _dir;
        private readonly string _indexPath;
        private List<SessionIndexEntry> _index = new List<SessionIndexEntry>();

        public SessionStore(string dataDir)
        {
            _dir = Path.Combine(dataDir, "sessions");
            if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
            _indexPath = Path.Combine(_dir, "index.json");
            _index = JsonFile.Load<List<SessionIndexEntry>>(_indexPath) ?? new List<SessionIndexEntry>();
            // 倒序固定：创建时间新者在列表顶部
            _index = _index.OrderByDescending(e => e.CreatedAt).ToList();
        }

        /// <summary>会话元数据列表（已按创建时间倒序）</summary>
        public List<(string Id, string Title, DateTime CreatedAt)> GetIndex()
        {
            return _index.Select(e => (e.Id, e.Title, e.CreatedAt)).ToList();
        }

        /// <summary>加载单个会话（含消息）</summary>
        public ChatSession LoadSession(string id)
        {
            var entry = _index.FirstOrDefault(e => e.Id == id);
            var session = JsonFile.Load<ChatSession>(SessionPath(id));
            if (entry != null)
            {
                session.Id = entry.Id;
                session.Title = entry.Title;
                session.CreatedAt = entry.CreatedAt;
            }
            return session;
        }

        /// <summary>新建会话（置顶）并持久化</summary>
        public ChatSession CreateSession()
        {
            var session = new ChatSession();
            _index.Insert(0, new SessionIndexEntry { Id = session.Id, Title = session.Title, CreatedAt = session.CreatedAt });
            JsonFile.Save(SessionPath(session.Id), session.Messages);
            SaveIndex();
            return session;
        }

        /// <summary>重命名会话</summary>
        public void RenameSession(string id, string newTitle)
        {
            var entry = _index.FirstOrDefault(e => e.Id == id);
            if (entry != null)
            {
                entry.Title = newTitle;
                SaveIndex();
            }
        }

        /// <summary>删除会话及其全部消息</summary>
        public void DeleteSession(string id)
        {
            _index.RemoveAll(e => e.Id == id);
            SaveIndex();
            try
            {
                var p = SessionPath(id);
                if (File.Exists(p)) File.Delete(p);
            }
            catch { /* 删除失败不弹窗 */ }
        }

        /// <summary>保存会话消息（本轮对话结束或停止后调用）</summary>
        public void SaveSessionMessages(ChatSession session)
        {
            JsonFile.Save(SessionPath(session.Id), session.Messages);
        }

        /// <summary>生成不重复的默认标题「新建会话 N」</summary>
        public string GenerateDefaultTitle()
        {
            const string baseName = "新建会话";
            if (!_index.Any(e => e.Title == baseName)) return baseName;
            for (int i = 2; i < int.MaxValue; i++)
            {
                var name = $"{baseName} {i}";
                if (!_index.Any(e => e.Title == name)) return name;
            }
            return baseName;
        }

        private string SessionPath(string id) => Path.Combine(_dir, id + ".json");

        private void SaveIndex() => JsonFile.Save(_indexPath, _index);
    }
}
