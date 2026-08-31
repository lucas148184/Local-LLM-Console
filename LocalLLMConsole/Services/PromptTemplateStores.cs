using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LocalLLMConsole.Models;

namespace LocalLLMConsole.Services
{
    /// <summary>
    /// 自定义快捷指令存储：./data/prompts.json（每次变更立即写）
    /// </summary>
    public class PromptStore
    {
        private readonly string _path;
        private List<PromptCommand> _items = new List<PromptCommand>();

        public PromptStore(string dataDir)
        {
            _path = Path.Combine(dataDir, "prompts.json");
            _items = JsonFile.Load<List<PromptCommand>>(_path) ?? new List<PromptCommand>();
        }

        public List<PromptCommand> Items => _items;

        /// <summary>名称是否已存在（编辑时排除自身场景由调用方先移除或比对）</summary>
        public bool NameExists(string name, string excludeName = null)
        {
            return _items.Any(p => p.Name == name && (excludeName == null || p.Name != excludeName));
        }

        public void Add(PromptCommand item)
        {
            _items.Add(item);
            Save();
        }

        /// <summary>更新指定旧名称的指令（用于编辑保存）</summary>
        public bool Update(string oldName, PromptCommand updated)
        {
            var idx = _items.FindIndex(p => p.Name == oldName);
            if (idx < 0) return false;
            updated.CreatedAt = _items[idx].CreatedAt;
            _items[idx] = updated;
            Save();
            return true;
        }

        public bool Remove(string name)
        {
            var removed = _items.RemoveAll(p => p.Name == name) > 0;
            if (removed) Save();
            return removed;
        }

        private void Save() => JsonFile.Save(_path, _items);
    }

    /// <summary>
    /// Modelfile 模板存储：./data/modelfiles.json 单文件集中存储（裁决 3）
    /// 同名直接覆盖不弹确认（裁决 15b）
    /// </summary>
    public class TemplateStore
    {
        private readonly string _path;
        private List<ModelfileTemplate> _items = new List<ModelfileTemplate>();

        public TemplateStore(string dataDir)
        {
            _path = Path.Combine(dataDir, "modelfiles.json");
            _items = JsonFile.Load<List<ModelfileTemplate>>(_path) ?? new List<ModelfileTemplate>();
        }

        public List<ModelfileTemplate> Items => _items;

        public ModelfileTemplate Find(string name) => _items.FirstOrDefault(t => t.Name == name);

        /// <summary>保存模板：同名覆盖（不确认），成功返回 true</summary>
        public bool Save(ModelfileTemplate template)
        {
            try
            {
                var idx = _items.FindIndex(t => t.Name == template.Name);
                if (idx >= 0) _items[idx] = template;
                else _items.Add(template);
                JsonFile.Save(_path, _items);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
