using System.Windows.Input;
namespace RustyLlama;

/// <summary>Asks for one line of text, such as a new name. Enter saves, Esc cancels.</summary>
internal sealed class TextPromptWindow : DialogWindow
{
    private readonly TextBox box = new() { MaxLength = 120 };
    internal string Value => box.Text;
    internal TextPromptWindow(Window owner, string title, string label, string value, string action) : base(title, 460, 230)
    {
        Owner = owner; MinHeight = 200; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        var save = Primary(new Button { Content = action, MinWidth = 96, IsDefault = true });
        save.Click += (_, _) => { DialogResult = true; };
        box.Text = value;
        var panel = new StackPanel { Margin = new(22, 18, 22, 18) };
        panel.Children.Add(Heading(title));
        Labeled(panel, label, box);
        panel.Children.Add(Footer(null, save));
        Content = panel;
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; DialogResult = true; } };
    }
}
