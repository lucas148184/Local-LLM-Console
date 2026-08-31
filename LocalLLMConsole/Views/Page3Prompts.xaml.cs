using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LocalLLMConsole.Helpers;
using LocalLLMConsole.Models;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// 页面 3 预设快捷指令面板：
    /// - 5 个固定文案预置按钮（B 方案跳转页面 2 填充输入框；生成中全禁用，裁决 1/17）
    /// - 自定义指令管理（新增/编辑表单校验、名称排序、prompts.json 持久化）
    /// </summary>
    public partial class Page3Prompts : UserControl, IAppPage
    {
        private class PromptItem
        {
            public PromptCommand Command;
            public Border Root;
        }

        private readonly List<PromptItem> _list = new List<PromptItem>();
        private string _editingName;   // 编辑模式：被编辑指令的名称；null=新增模式
        private bool _suppressValidation;

        public Page3Prompts()
        {
            InitializeComponent();
            BuildPresetButtons();
            RebuildPromptList();
            SetGenerationState(MainWindow.Current?.IsGenerating ?? false);
        }

        public void OnNavigatedTo() { }

        // ==================== 预置快捷按钮 ====================

        private void BuildPresetButtons()
        {
            foreach (var (label, prompt) in PredefinedPrompts.Items)
            {
                var btn = new Button
                {
                    Content = label,
                    Style = (Style)FindResource("SecondaryButton"),
                    MinWidth = 140,
                    Margin = new Thickness(0, 0, 12, 12),
                    Padding = new Thickness(16, 0, 16, 0)
                };
                var captured = prompt;
                btn.Click += (s, e) => JumpToChatWithPrompt(captured);
                PresetPanel.Children.Add(btn);
            }
        }

        /// <summary>裁决 17：页面 2 生成中 5 个预置按钮全部禁用，结束后恢复</summary>
        public void SetGenerationState(bool generating)
        {
            foreach (var child in PresetPanel.Children.OfType<Button>())
                child.IsEnabled = !generating;
        }

        /// <summary>
        /// B 方案五步（蓝图 6.1）：切页面 2（三处同步+150ms 淡入）→ 无会话自动新建
        /// → 提示词填入（空则填入、有草稿末尾换行追加）→ 聚焦光标至末尾 → 等待用户发送
        /// </summary>
        private void JumpToChatWithPrompt(string prompt)
        {
            try
            {
                MainWindow.Current.NavigateTo(1); // 步骤 1：页面 2 + 导航 + 状态栏同步
                var page2 = MainWindow.Current.GetPage(1) as Page2Chat;
                page2?.FillFromPreset(prompt);    // 步骤 2~4
            }
            catch (Exception ex)
            {
                // 页面 2 构建异常：停留页面 3，不填充、不弹窗（蓝图 8.4）
                AppServices.LogInternal("预置按钮跳转失败: " + ex.Message);
            }
        }

        // ==================== 自定义指令：表单 ====================

        private void TxtName_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressValidation) return;
            ErrName.Visibility = Visibility.Collapsed;
            UIHelper.SetHasError(TxtName, false);
        }

        private void TxtPrompt_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressValidation) return;
            ErrPrompt.Visibility = Visibility.Collapsed;
            UIHelper.SetHasError(TxtPrompt, false);
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var name = TxtName.Text?.Trim() ?? "";
            var prompt = TxtPrompt.Text ?? "";

            bool ok = true;
            if (string.IsNullOrEmpty(name))
            {
                ErrName.Text = "指令名称不能为空";
                ErrName.Visibility = Visibility.Visible;
                UIHelper.SetHasError(TxtName, true);
                ok = false;
            }
            else if (AppServices.Prompts.NameExists(name, _editingName))
            {
                ErrName.Text = "该指令名称已存在";
                ErrName.Visibility = Visibility.Visible;
                UIHelper.SetHasError(TxtName, true);
                ok = false;
            }
            if (string.IsNullOrWhiteSpace(prompt))
            {
                ErrPrompt.Visibility = Visibility.Visible;
                UIHelper.SetHasError(TxtPrompt, true);
                ok = false;
            }
            if (!ok) return;

            if (_editingName == null)
            {
                AppServices.Prompts.Add(new PromptCommand { Name = name, Prompt = prompt });
            }
            else
            {
                AppServices.Prompts.Update(_editingName, new PromptCommand { Name = name, Prompt = prompt });
            }

            ClearForm();   // 清空表单，退出编辑态回到新增模式
            RebuildPromptList();
        }

        private void BtnCancelEdit_Click(object sender, RoutedEventArgs e)
        {
            ClearForm();   // 清空表单、退出编辑模式、取消高亮、不保存
            RebuildPromptList();
        }

        private void ClearForm()
        {
            _editingName = null;
            _suppressValidation = true;
            TxtName.Clear();
            TxtPrompt.Clear();
            _suppressValidation = false;
            ErrName.Visibility = Visibility.Collapsed;
            ErrPrompt.Visibility = Visibility.Collapsed;
            UIHelper.SetHasError(TxtName, false);
            UIHelper.SetHasError(TxtPrompt, false);
            FormTitle.Text = "新增指令";
            BtnCancelEdit.Visibility = Visibility.Collapsed; // 取消编辑仅编辑模式显示
        }

        // ==================== 自定义指令：列表 ====================

        private void RebuildPromptList()
        {
            PromptListPanel.Children.Clear();
            _list.Clear();

            // 名称排序：中文拼音 / 英文字母 / 数字数值，升序；同名按创建时间正序（裁决 13b）
            var zh = CultureInfo.GetCultureInfo("zh-CN");
            var sorted = AppServices.Prompts.Items
                .OrderBy(p => p.Name, Comparer<string>.Create((a, b) => string.Compare(a, b, false, zh)))
                .ThenBy(p => p.CreatedAt)
                .ToList();

            for (int i = 0; i < sorted.Count; i++)
            {
                var item = new PromptItem { Command = sorted[i] };

                var root = new Border
                {
                    Style = (Style)FindResource("EntryBorderStyle"),
                    Height = 56,
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, i == 0 ? 0 : 4, 0, 0)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textCol = VerticalStack();
                var nameText = new TextBlock
                {
                    Text = sorted[i].Name,
                    FontSize = 13,
                    Foreground = (Brush)FindResource("BrushText"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var preview = new TextBlock
                {
                    Text = sorted[i].Prompt,
                    FontSize = 12,
                    Foreground = (Brush)FindResource("BrushText2"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                textCol.Children.Add(nameText);
                textCol.Children.Add(preview);
                Grid.SetColumn(textCol, 0);

                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                var btnEdit = new Button { Content = "编辑", Style = (Style)FindResource("TextButton") };
                var btnDelete = new Button { Content = "删除", Style = (Style)FindResource("TextButton"), Margin = new Thickness(4, 0, 0, 0) };
                var captured = item;
                btnEdit.Click += (s, e) => StartEdit(captured);
                btnDelete.Click += (s, e) => _ = DeletePromptAsync(captured);
                buttons.Children.Add(btnEdit);
                buttons.Children.Add(btnDelete);
                Grid.SetColumn(buttons, 1);

                grid.Children.Add(textCol);
                grid.Children.Add(buttons);
                root.Child = grid;

                item.Root = root;
                _list.Add(item);
                PromptListPanel.Children.Add(root);
            }

            ListTitle.Text = $"已保存指令（{sorted.Count}）";
            PromptEmptyText.Visibility = sorted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // C# 辅助：避免表达式歧义的小封装
        private static StackPanel VerticalStack() => new StackPanel();

        private void StartEdit(PromptItem item)
        {
            // 同时只编辑一条；切换编辑直接换目标，原未保存修改丢失（蓝图 6.2.2）
            _editingName = item.Command.Name;
            UIHelper.SetIsSelected(item.Root, true);
            foreach (var it in _list.Where(x => x != item))
                UIHelper.SetIsSelected(it.Root, false);

            FormTitle.Text = "编辑指令";
            BtnCancelEdit.Visibility = Visibility.Visible;
            _suppressValidation = true;
            TxtName.Text = item.Command.Name;
            TxtPrompt.Text = item.Command.Prompt;
            _suppressValidation = false;
            ErrName.Visibility = Visibility.Collapsed;
            ErrPrompt.Visibility = Visibility.Collapsed;

            // 页面滚动使表单可见；名称框聚焦全选
            FormTitle.BringIntoView();
            TxtName.Focus();
            TxtName.SelectAll();
        }

        private async Task DeletePromptAsync(PromptItem item)
        {
            var dlg = new ConfirmDeleteDialog(item.Command.Name);
            var confirmed = await MainWindow.Current.ShowDialogAsync(dlg);
            if (!confirmed) return;

            AppServices.Prompts.Remove(item.Command.Name);
            if (_editingName == item.Command.Name)
                ClearForm(); // 删除正编辑的指令同时退出编辑清空表单
            RebuildPromptList();
        }
    }

    /// <summary>
    /// 预置按钮固定文案与提示词（蓝图 6.1：按钮文字一字不可改动；
    /// 提示词内容由产品侧另行提供，以下默认值可直接替换）
    /// </summary>
    public static class PredefinedPrompts
    {
        public static readonly (string Label, string Prompt)[] Items =
        {
            ("生成 BAT 系统脚本",
             "请为我生成一个 Windows BAT 批处理脚本，用来说明以下需求："),
            ("生成 PowerShell 脚本",
             "请为我生成一个 Windows PowerShell 脚本，用来说明以下需求："),
            ("文本内容智能总结",
             "请对以下文本内容进行智能总结，提炼核心要点并按条目输出：\n\n"),
            ("代码报错调试修复",
             "以下是我在运行代码时遇到的报错信息，请分析根本原因并给出修复后的完整代码：\n\n"),
            ("Windows 系统优化建议",
             "请从性能、安全、日常维护三个方面，为 Windows 系统给出可操作优化建议，并说明每项操作的风险等级：")
        };
    }
}
