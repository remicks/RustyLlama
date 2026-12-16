namespace RustyLlama;

/// <summary>Write, change and delete your own task presets. Each can have a /shortcut to apply it from the message box.</summary>
internal sealed class PresetsWindow : DialogWindow
{
    private readonly App app;
    private readonly List<CustomPreset> presets;
    private readonly ListBox list = new() { MinHeight = 120 };
    private readonly TextBox name = new() { MaxLength = TaskPresets.MaxName };
    private readonly TextBox shortcut = new() { MaxLength = 20 };
    private readonly TextBox instructions = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = TaskPresets.MaxInstructions };
    private readonly TextBlock status = Muted("", 0);
    private readonly Button add = new() { Content = "New preset" }, save, remove = new() { Content = "Delete" };
    private CustomPreset? editing;
    internal bool Changed { get; private set; }

    internal PresetsWindow(Window owner, App app) : base("Task presets", 720, 560)
    {
        Owner = owner; this.app = app;
        presets = app.Settings.CustomPresets.Select(p => new CustomPreset { Id = p.Id, Name = p.Name, Shortcut = p.Shortcut, Instructions = p.Instructions }).ToList();
        save = Primary(new Button { Content = "Save preset" });
        var root = new DockPanel { Margin = new(22, 18, 22, 18) };
        var top = new StackPanel(); top.Children.Add(Heading("Task presets"));
        top.Children.Add(Muted("A preset adds instructions to your messages. Pick one under Chat › Options › Task, or start a message with its shortcut, for example /" +
            TaskPresets.All[1].Shortcut + " to use " + TaskPresets.All[1].Label + ". Built-in: " + string.Join(", ", TaskPresets.All.Select(p => p.Label + " (/" + p.Shortcut + ")")) + "."));
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        var footer = Footer(status, add, remove, save); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var body = new Grid(); body.ColumnDefinitions.Add(new() { Width = new GridLength(220) }); body.ColumnDefinitions.Add(new() { Width = new GridLength(16) }); body.ColumnDefinitions.Add(new());
        var left = new DockPanel(); var listLabel = FieldLabel("Your presets"); listLabel.Margin = new(0, 0, 0, 4); DockPanel.SetDock(listLabel, Dock.Top); left.Children.Add(listLabel); left.Children.Add(list);
        System.Windows.Automation.AutomationProperties.SetName(list, "Your presets");
        var fields = new StackPanel(); Grid.SetColumn(fields, 2);
        Labeled(fields, "Name", name); Labeled(fields, "Shortcut (optional, without the slash)", shortcut); Labeled(fields, "Instructions", instructions);
        ((FrameworkElement)fields.Children[0]).Margin = new(0, 0, 0, 2);
        body.Children.Add(left); body.Children.Add(fields); root.Children.Add(body);
        Content = root;
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is CustomPreset p) Edit(p); };
        add.Click += (_, _) => { list.SelectedItem = null; Edit(new CustomPreset()); name.Focus(); };
        save.Click += (_, _) => Save();
        remove.Click += (_, _) => Delete();
        Refresh(); Edit(presets.FirstOrDefault() ?? new CustomPreset());
        if (presets.Count > 0) list.SelectedIndex = 0;
    }
    private void Refresh()
    {
        list.ItemsSource = null; list.ItemsSource = presets;
        list.DisplayMemberPath = nameof(CustomPreset.Name);
    }
    private void Edit(CustomPreset preset)
    {
        editing = preset; name.Text = preset.Name; shortcut.Text = preset.Shortcut; instructions.Text = preset.Instructions;
        remove.IsEnabled = presets.Contains(preset); status.Text = "";
    }
    internal bool Save()
    {
        if (editing is null) return false;
        var draft = new CustomPreset { Id = editing.Id, Name = name.Text.Trim(), Shortcut = shortcut.Text.Trim().TrimStart('/').ToLowerInvariant(), Instructions = instructions.Text.Trim() };
        if (TaskPresets.Problem(draft, presets) is { } problem) { Status.Problem(status, problem); return false; }
        if (!presets.Contains(editing) && presets.Count >= TaskPresets.MaxCustom) { Status.Problem(status, $"You can keep up to {TaskPresets.MaxCustom} presets."); return false; }
        editing.Name = draft.Name; editing.Shortcut = draft.Shortcut; editing.Instructions = draft.Instructions;
        if (!presets.Contains(editing)) presets.Add(editing);
        bool saved = Commit(); Refresh(); list.SelectedItem = editing;
        if (!saved) { Status.Problem(status, "The preset couldn't be saved. Check free space and folder access."); return false; }
        status.Text = "Saved.";
        return true;
    }
    private void Delete()
    {
        if (editing is null || !presets.Contains(editing)) return;
        if (Dialogs.Show(this, "Delete the preset \"" + editing.Name + "\"?", "Delete preset", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        presets.Remove(editing); bool saved = Commit(); Refresh();
        Edit(presets.FirstOrDefault() ?? new CustomPreset()); if (presets.Count > 0) list.SelectedIndex = 0;
        if (saved) status.Text = "Deleted."; else Status.Problem(status, "The change couldn't be saved. Check free space and folder access.");
    }
    private bool Commit()
    {
        app.Settings.CustomPresets = presets.Select(p => new CustomPreset { Id = p.Id, Name = p.Name, Shortcut = p.Shortcut, Instructions = p.Instructions }).ToList();
        if (app.Settings.TaskPreset.StartsWith(TaskPresets.CustomPrefix) && !app.Settings.CustomPresets.Any(p => TaskPresets.CustomPrefix + p.Id == app.Settings.TaskPreset)) app.Settings.TaskPreset = TaskPresets.All[0].Id;
        Changed = true;
        return app.Save();
    }
    internal void FillForTest(string presetName, string presetShortcut, string text) { Edit(new CustomPreset()); name.Text = presetName; shortcut.Text = presetShortcut; instructions.Text = text; }
}
