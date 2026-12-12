using W = System.Windows;
using UI = System.Windows.Controls;

namespace SharePrototype;

internal static class StudioDialogs
{
    internal static void Notice(W.Window owner, string title, string message)
    {
        var content = new UI.StackPanel();
        content.Children.Add(new UI.TextBlock { Text = message, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 0, 0, 20) });
        var close = new UI.Button { Content = "Close", IsCancel = true, IsDefault = true, HorizontalAlignment = W.HorizontalAlignment.Right };
        content.Children.Add(close);
        var window = Create(owner, title, content);
        close.Click += (_, _) => window.DialogResult = true;
        window.ShowDialog();
    }
    static W.Window Create(W.Window owner, string title, UI.StackPanel content)
    {
        return new W.Window { Owner = owner, Title = title, ShowInTaskbar = false, Style = (W.Style)W.Application.Current.FindResource(typeof(W.Window)), Width = 540, SizeToContent = W.SizeToContent.Height, MaxHeight = 680, MinHeight = 230, ResizeMode = W.ResizeMode.NoResize, WindowStartupLocation = W.WindowStartupLocation.CenterOwner, Content = new UI.Border { Margin = new W.Thickness(24), Child = content } };
    }
    internal static string? Prompt(W.Window owner, string title, string description, string initial, Func<string, string?>? validate = null)
    {
        var stack = new UI.StackPanel();
        stack.Children.Add(new UI.TextBlock { Text = description, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 0, 0, 16) });
        var input = new UI.TextBox { Text = initial, Margin = new W.Thickness(0, 0, 0, 20) }; stack.Children.Add(input);
        var error = new UI.TextBlock { TextWrapping = W.TextWrapping.Wrap, Visibility = W.Visibility.Collapsed, Margin = new W.Thickness(0, 0, 0, 12), Style = (W.Style)W.Application.Current.FindResource("MutedText") };
        stack.Children.Add(error);
        var actions = new UI.StackPanel { Orientation = UI.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Right };
        var cancel = new UI.Button { Content = "Cancel", IsCancel = true, Margin = new W.Thickness(0, 0, 10, 0) };
        var save = new UI.Button { Content = "Save", IsDefault = true, Style = (W.Style)System.Windows.Application.Current.FindResource("Primary") };
        actions.Children.Add(cancel); actions.Children.Add(save); stack.Children.Add(actions);
        var window = Create(owner, title, stack);
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            string? message = validate?.Invoke(input.Text.Trim());
            if (message is not null) { error.Text = message; error.Visibility = W.Visibility.Visible; return; }
            window.DialogResult = true;
        };
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }
    internal static int Pick(W.Window owner, string title, string description, string[] items)
    {
        var stack = new UI.StackPanel();
        stack.Children.Add(new UI.TextBlock { Text = description, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 0, 0, 16) });
        var list = new UI.ListBox { MaxHeight = 340, MinHeight = 80, ItemsSource = items, Margin = new W.Thickness(0, 0, 0, 20) };
        if (items.Length > 0) list.SelectedIndex = 0;
        stack.Children.Add(list);
        var actions = new UI.StackPanel { Orientation = UI.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Right };
        var cancel = new UI.Button { Content = "Cancel", IsCancel = true, Margin = new W.Thickness(0, 0, 10, 0) };
        var add = new UI.Button { Content = "Add source", IsDefault = true, IsEnabled = items.Length > 0, Style = (W.Style)System.Windows.Application.Current.FindResource("Primary") };
        actions.Children.Add(cancel); actions.Children.Add(add); stack.Children.Add(actions);
        var window = Create(owner, title, stack);
        add.Click += (_, _) => { if (list.SelectedIndex >= 0) window.DialogResult = true; };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) window.DialogResult = true; };
        window.Loaded += (_, _) => list.Focus();
        return window.ShowDialog() == true ? list.SelectedIndex : -1;
    }
}
