using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
namespace RustyLlama;

/// <summary>Shared shell for the app's code-built dialogs: theme resources, the dark title bar, a heading, labelled fields and a
/// right-aligned button row whose Close button also answers Esc (and reads Cancel while work is running).</summary>
internal abstract class DialogWindow : Window
{
    protected Button CloseButton { get; } = new() { Content = "Close", MinWidth = 96, Margin = new(0) };
    protected DialogWindow(string title, double width, double height)
    {
        Title = title; Width = width; Height = height; MinWidth = Math.Min(width, 520); MinHeight = Math.Min(height, 460);
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        SourceInitialized += (_, _) => ThemeManager.TitleBar(this);
        // KeyDown (not Preview) so an open drop-down or a text box that handles Esc keeps it.
        KeyDown += (_, e) => { if (e.Key == Key.Escape && CloseButton.IsEnabled) { e.Handled = true; CloseButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); } };
        CloseButton.Click += (_, _) => CloseRequested();
        Loaded += (_, _) => Accessibility.NameUnlabelledControls(this);
    }
    /// <summary>Close, or cancel running work first. Windows with background work override this.</summary>
    protected virtual void CloseRequested() => Close();
    /// <summary>Shows Cancel on the close button while work runs, Close otherwise.</summary>
    protected void SetWorking(bool working) => CloseButton.Content = working ? "Cancel" : "Close";

    internal static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
        block.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFontFamily"); return block;
    }
    internal static TextBlock Muted(string text, double bottom = 12)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new(0, 0, 0, bottom) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); return block;
    }
    internal static TextBlock FieldLabel(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 2) };
    /// <summary>Adds a label and its control, and gives the control the label as its accessible name.</summary>
    internal static T Labeled<T>(Panel panel, string label, T control) where T : FrameworkElement
    {
        var caption = FieldLabel(label); panel.Children.Add(caption); panel.Children.Add(control);
        AutomationProperties.SetLabeledBy(control, caption); AutomationProperties.SetName(control, label); return control;
    }
    internal static Button Primary(Button button) { button.SetResourceReference(StyleProperty, "PrimaryButton"); return button; }
    /// <summary>Status line, then a right-aligned row: the given actions followed by Close.</summary>
    protected FrameworkElement Footer(TextBlock? status, params Button[] actions)
    {
        var footer = new StackPanel { Margin = new(0, 12, 0, 0) };
        if (status is not null) { status.Margin = new(0, 0, 0, 10); footer.Children.Add(status); }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var action in actions) { action.Margin = new(0, 0, 8, 0); row.Children.Add(action); }
        row.Children.Add(CloseButton); footer.Children.Add(row); return footer;
    }
}

/// <summary>Message boxes with an owner window, a fitting icon and, for Yes/No questions, No as the safe default.</summary>
internal static class Dialogs
{
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        if (icon == MessageBoxImage.None) icon = buttons == MessageBoxButton.OK ? MessageBoxImage.Information : MessageBoxImage.Question;
        if (defaultResult == MessageBoxResult.None && buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel) defaultResult = MessageBoxResult.No;
        return owner is { IsLoaded: true, IsVisible: true } ? MessageBox.Show(owner, text, caption, buttons, icon, defaultResult) : MessageBox.Show(text, caption, buttons, icon, defaultResult);
    }
    public static bool Confirm(Window? owner, string text, string caption, bool destructive = false) =>
        Show(owner, text, caption, MessageBoxButton.YesNo, destructive ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.Yes;
    public static void Problem(Window? owner, string text, string caption) => Show(owner, text, caption, MessageBoxButton.OK, MessageBoxImage.Warning);
}

/// <summary>Inline status lines are muted by default; a problem shows in the theme's error colour until the text next changes.</summary>
internal static class Status
{
    private static readonly HashSet<TextBlock> hooked = [];
    private static TextBlock? marking;
    public static void Problem(TextBlock target, string text)
    {
        if (hooked.Add(target))
            DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(target, (_, _) => { if (!ReferenceEquals(marking, target)) target.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); });
        marking = target;
        try { target.Text = text; } finally { marking = null; }
        target.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
    }
}

/// <summary>Gives controls an accessible name when the UI only shows a caption beside them.</summary>
internal static class Accessibility
{
    /// <summary>Names icon-plus-text buttons by their text, and inputs by the caption placed just before them.</summary>
    public static void NameUnlabelledControls(DependencyObject root)
    {
        foreach (var element in Descendants(root))
        {
            if (element is Button { Content: Panel content } button && AutomationProperties.GetName(button).Length == 0)
            {
                var words = string.Join(" ", Descendants(content).OfType<TextBlock>().Select(t => t.Text).Where(t => t.Length > 1 || t.Any(char.IsLetterOrDigit)));
                if (words.Length > 0) AutomationProperties.SetName(button, words);
            }
            if (element is Panel panel)
            {
                TextBlock? caption = null;
                foreach (UIElement child in panel.Children)
                {
                    if (child is TextBlock text && text.Text.Length is > 0 and < 120) { caption = text; continue; }
                    if (caption is not null && Input(child) is { } input && AutomationProperties.GetName(input).Length == 0 && AutomationProperties.GetLabeledBy(input) is null)
                        AutomationProperties.SetName(input, caption.Text);
                    caption = null;
                }
            }
        }
    }
    private static Control? Input(UIElement element) => element switch
    {
        TextBox or ComboBox or PasswordBox or ListBox => (Control)element,
        DockPanel dock => dock.Children.OfType<Control>().FirstOrDefault(c => c is TextBox or ComboBox or PasswordBox),
        _ => null,
    };
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}

/// <summary>
/// Button rows that wrap on narrow windows (sidebar mode). <c>local:Layout.RowGap="8"</c> on a WrapPanel adds that gap
/// under each item and takes it off the panel's own bottom margin, so a row that fits on one line looks the same as before.
/// </summary>
internal static class Layout
{
    public static readonly DependencyProperty RowGapProperty =
        DependencyProperty.RegisterAttached("RowGap", typeof(double), typeof(Layout), new PropertyMetadata(0.0, RowGapChanged));
    public static double GetRowGap(DependencyObject element) => (double)element.GetValue(RowGapProperty);
    public static void SetRowGap(DependencyObject element, double value) => element.SetValue(RowGapProperty, value);
    private static void RowGapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel panel || e.OldValue is double old && old != 0) return; // set once, from XAML
        var gap = (double)e.NewValue;
        panel.Margin = new Thickness(panel.Margin.Left, panel.Margin.Top, panel.Margin.Right, panel.Margin.Bottom - gap);
        void AddGaps(object? sender, RoutedEventArgs args)
        {
            panel.Loaded -= AddGaps; // once: Loaded fires again whenever the panel re-enters the tree
            foreach (var child in panel.Children.OfType<FrameworkElement>())
                child.Margin = new Thickness(child.Margin.Left, child.Margin.Top, child.Margin.Right, child.Margin.Bottom + gap);
        }
        panel.Loaded += AddGaps;
    }
}
