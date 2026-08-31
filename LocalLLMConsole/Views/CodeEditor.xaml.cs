using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// Modelfile 代码编辑器：行号槽 48px + 编辑区，垂直滚动同步；
    /// Tab 插入 4 空格不跳出；不自动换行；行高 18px 严格一致
    /// </summary>
    public partial class CodeEditor : UserControl
    {
        private ScrollViewer _codeScroll;
        private bool _syncing;

        public CodeEditor()
        {
            InitializeComponent();
            CodeBox.ApplyTemplate();
            _codeScroll = FindScrollViewer(CodeBox);
            UpdateLineNumbers();
        }

        public string Text
        {
            get => CodeBox.Text;
            set
            {
                CodeBox.Text = value ?? "";
                UpdateLineNumbers();
            }
        }

        public bool IsReadOnly
        {
            get => CodeBox.IsReadOnly;
            set => CodeBox.IsReadOnly = value;
        }

        public new bool IsEnabled
        {
            get => CodeBox.IsEnabled;
            set => CodeBox.IsEnabled = value;
        }

        public void FocusEditor() => CodeBox.Focus();

        private void CodeBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateLineNumbers();
        }

        private void UpdateLineNumbers()
        {
            var lines = CodeBox.Text.Split('\n').Length;
            if (lines < 1) lines = 1;
            var sb = new System.Text.StringBuilder();
            for (int i = 1; i <= lines; i++)
                sb.AppendLine(i.ToString());
            LineNumberText.Text = sb.ToString();
        }

        private void CodeBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Tab 键插入 4 个空格，焦点不跳出（蓝图 7.4）
            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                const string fourSpaces = "    ";
                int caret = CodeBox.CaretIndex;
                if (CodeBox.SelectionLength > 0)
                {
                    CodeBox.SelectedText = fourSpaces;
                    CodeBox.CaretIndex = CodeBox.SelectionStart + CodeBox.SelectionLength;
                }
                else
                {
                    CodeBox.Text = CodeBox.Text.Insert(caret, fourSpaces);
                    CodeBox.CaretIndex = caret + fourSpaces.Length;
                }
            }
        }

        private void CodeBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("BrushAccent"); // 聚焦边框转蓝
        }

        private void CodeBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("BrushBorder");
        }

        // 滚动同步：行号槽跟随编辑区垂直滚动（行号槽不随横向滚动移动）
        private void CodeScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_syncing) return;
            _syncing = true;
            LineNumberScroll.ScrollToVerticalOffset(_codeScroll.VerticalOffset);
            _syncing = false;
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            if (root is ScrollViewer sv) return sv;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var result = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (result != null) return result;
            }
            return null;
        }
    }
}
