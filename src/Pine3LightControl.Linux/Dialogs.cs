using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pine3LightControl.Core.Lights;

namespace Pine3LightControl;

/// <summary>Caixas de mensagem e escolha de cor (o Avalonia não traz as do sistema).</summary>
internal static class Dialogs
{
    public static async Task<bool> AskAsync(Window owner, string text) =>
        await Create(Text(text), "Yes", "No").ShowDialog<bool?>(owner) == true;

    public static Task InfoAsync(Window owner, string text) => Create(Text(text), "OK", null).ShowDialog<bool?>(owner);

    public static async Task<RgbColor?> PickColorAsync(Window owner, RgbColor current)
    {
        var view = new ColorView
        {
            Color = Color.FromRgb(current.R, current.G, current.B),
            IsAlphaEnabled = false,
            IsAlphaVisible = false,
            MinWidth = 380,
        };
        if (await Create(view, "OK", "Cancel").ShowDialog<bool?>(owner) != true) return null;
        return new RgbColor(view.Color.R, view.Color.G, view.Color.B);
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 };

    private static Window Create(Control content, string accept, string? cancel)
    {
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0),
        };
        var w = new Window
        {
            Title = "Pine3 Light Control",
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 320,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Children = { content, buttons } },
        };
        var ok = new Button { Content = accept, IsDefault = true, Classes = { "accent" }, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => w.Close(true);
        buttons.Children.Add(ok);
        if (cancel is not null)
        {
            var no = new Button { Content = cancel, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            no.Click += (_, _) => w.Close(false);
            buttons.Children.Add(no);
        }
        w.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) w.Close(false); };
        return w;
    }
}
