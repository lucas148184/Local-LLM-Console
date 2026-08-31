using System;
using System.Windows;

namespace LocalLLMConsole.Helpers
{
    /// <summary>
    /// UI 附加属性：列表条目选中态（样式触发器使用）
    /// </summary>
    public static class UIHelper
    {
        public static readonly DependencyProperty IsSelectedProperty =
            DependencyProperty.RegisterAttached(
                "IsSelected", typeof(bool), typeof(UIHelper),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static bool GetIsSelected(DependencyObject obj) => (bool)obj.GetValue(IsSelectedProperty);
        public static void SetIsSelected(DependencyObject obj, bool value) => obj.SetValue(IsSelectedProperty, value);

        /// <summary>
        /// 输入框错误态（边框转红，样式触发器使用）
        /// </summary>
        public static readonly DependencyProperty HasErrorProperty =
            DependencyProperty.RegisterAttached(
                "HasError", typeof(bool), typeof(UIHelper),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static bool GetHasError(DependencyObject obj) => (bool)obj.GetValue(HasErrorProperty);
        public static void SetHasError(DependencyObject obj, bool value) => obj.SetValue(HasErrorProperty, value);
    }
}
