using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SparkDesk.Services;

namespace SparkDesk.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    internal void Initialize(ThemeManager themes, Action<string> notify)
    {
        void UpdateHint()
        {
            var mode = themes.Effective == ThemeChoice.Dark ? "深色" : "浅色";
            ThemeHint.Text = themes.Choice == ThemeChoice.System
                ? $"跟随 Windows 应用模式 · 当前为{mode}"
                : "切换后立即生效，自动保存到本机";
        }

        GlassToggle.IsChecked = themes.LiquidGlass;
        GlassToggle.Click += (_, _) =>
        {
            var enabled = GlassToggle.IsChecked == true;
            if (SystemParameters.ClientAreaAnimation &&
                GlassToggle.Template.FindName("Knob", GlassToggle) is FrameworkElement knob)
            {
                var slide = new TranslateTransform();
                knob.RenderTransform = slide;
                slide.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(enabled ? -18 : 18, 0, TimeSpan.FromMilliseconds(330))
                    {
                        EasingFunction = new BackEase { Amplitude = 0.65, EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
            }
            if (!themes.SetLiquidGlass(enabled))
                notify("按钮效果已切换，但无法保存到本机。");
        };

        foreach (RadioButton option in ThemeOptions.Children)
        {
            var choice = (ThemeChoice)option.Tag;
            option.IsChecked = themes.Choice == choice;
            option.Checked += (_, _) =>
            {
                if (!themes.Select(choice))
                    notify("主题已切换，但无法保存到本机。");
                UpdateHint();
            };
        }
        themes.PaletteChanged += UpdateHint;
        UpdateHint();
    }
}
