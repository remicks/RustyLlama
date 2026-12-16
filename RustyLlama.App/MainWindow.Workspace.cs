using Microsoft.Win32;
namespace RustyLlama;

/// <summary>Projects, memory and the chat toolbar's project picker and web search toggle.</summary>
public partial class MainWindow
{
    private sealed record ProjectChoice(string? Id, string Label) { public override string ToString() => Label; }
    /// <summary>Project for new chats; an open saved chat uses its own.</summary>
    private string? activeProjectId;
    private bool loadingProjects;
    private Project? editingProject;
    internal string? CurrentProjectId => conversation is { } saved ? saved.ProjectId : activeProjectId;
    private async void ProjectsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Projects");
    private async void MemoryClick(object sender, RoutedEventArgs e) => await NavigateAsync("Memory");

    // ---- Chat toolbar ----------------------------------------------------------------------------
    internal void RefreshChatProjects()
    {
        loadingProjects = true;
        try
        {
            var choices = new List<ProjectChoice> { new(null, "None") };
            choices.AddRange(Projects.List().Select(p => new ProjectChoice(p.Id, p.Name)));
            ChatProjectPicker.ItemsSource = choices;
            var current = CurrentProjectId;
            ChatProjectPicker.SelectedItem = choices.FirstOrDefault(c => c.Id == current) ?? choices[0];
        }
        finally { loadingProjects = false; }
    }
    private void ChatProjectChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingProjects || ChatProjectPicker.SelectedItem is not ProjectChoice choice) return;
        if (choice.Id == CurrentProjectId) return;
        if (chatBusy || history.Count != 0 || pendingAttachments.Count != 0 || !string.IsNullOrWhiteSpace(draftText))
        {
            RefreshChatProjects();
            _ = ShowPageNoticeAsync("Start a new chat before changing project. Existing turns and drafts stay in their current project.", "Change project");
            return;
        }
        ResetDestinationReview(); activeProjectId = choice.Id;
        if (conversation is not null) conversation.ProjectId = choice.Id;
    }
    internal void RefreshWebSearchToggle()
    {
        var backend = CurrentBackend(out _);
        WebSearchToggle.IsEnabled = backend?.SupportsWebSearch == true;
        WebSearchToggle.IsChecked = WebSearchToggle.IsEnabled && app.Settings.WebSearchEnabled;
        WebSearchToggle.Opacity = WebSearchToggle.IsEnabled ? 1 : 0.5;
    }
    private void WebSearchToggleClick(object sender, RoutedEventArgs e) { app.Settings.WebSearchEnabled = WebSearchToggle.IsChecked == true; app.Save(); }

    // ---- Projects page ---------------------------------------------------------------------------
    internal void LoadProjectsPage(string? select = null)
    {
        var list = Projects.List();
        ProjectList.ItemsSource = list;
        ProjectList.SelectedItem = list.FirstOrDefault(p => p.Id == (select ?? editingProject?.Id)) ?? list.FirstOrDefault();
        if (list.Count == 0) ShowProject(null);
    }
    private void ShowProject(Project? project)
    {
        editingProject = project; ProjectEditor.IsEnabled = project is not null;
        ProjectNameBox.Text = project?.Name ?? ""; ProjectInstructionsBox.Text = project?.Instructions ?? "";
        ProjectFilesList.ItemsSource = project?.Files.ToList();
        ProjectDestinations.ItemsSource = project?.Destinations?.ToList();
        ProjectStatus.Text = project is null ? "Create a project to get started." : "";
    }
    private void AllowProjectDestinationClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is not { } project) return;
        var target = CurrentDestination();
        if (!target.IsRemote || CurrentBackend(out _) is null)
        { ProjectStatus.Text = "Select and configure the remote model in Chat first."; return; }
        if (Dialogs.Show(this, "Allow this project to send to " + target.Display + "? Saved context still requires separate approval.", "Allow project destination", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes || target != CurrentDestination()) return;
        var rules = project.Destinations ??= [];
        if (!rules.Any(rule => rule?.Kind == target.Kind && rule.Identity == target.Identity))
            rules.Add(new(target.Kind, target.Identity, target.Display));
        SaveProjectPolicy(project);
    }
    private void RemoveProjectDestinationClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is not { } project || ProjectDestinations.SelectedItem is not ProjectDestinationRule rule) return;
        project.Destinations?.Remove(rule);
        SaveProjectPolicy(project);
    }
    private void SaveProjectPolicy(Project project)
    {
        try
        {
            Projects.Save(project);
            ProjectDestinations.ItemsSource = project.Destinations?.ToList();
            ProjectStatus.Text = "Project destinations saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            editingProject = Projects.Get(project.Id);
            ProjectDestinations.ItemsSource = editingProject?.Destinations?.ToList();
            ProjectStatus.Text = "Destination rule was not saved.";
        }
    }
    private void ProjectSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowProject(ProjectList.SelectedItem as Project);
    private void NewProjectClick(object sender, RoutedEventArgs e)
    {
        var project = new Project { Name = "New project" };
        try { Projects.Save(project); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Problem(ProjectStatus, "The project couldn't be created. Check free space and folder access."); return; }
        LoadProjectsPage(project.Id); RefreshChatProjects(); ProjectNameBox.Focus(); ProjectNameBox.SelectAll();
    }
    private void SaveProjectClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is null) return;
        var name = ProjectNameBox.Text.Trim();
        if (name.Length == 0) { ProjectStatus.Text = "Give the project a name."; return; }
        editingProject.Name = name; editingProject.Instructions = ProjectInstructionsBox.Text;
        // On failure the editor keeps what was typed, so nothing is lost and Save can be tried again.
        try { Projects.Save(editingProject); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Problem(ProjectStatus, "The project wasn't saved. Check free space and folder access, then try again."); return; }
        LoadProjectsPage(editingProject.Id); RefreshChatProjects();
        ProjectStatus.Text = "Project saved.";
    }
    private void DeleteProjectClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is null) return;
        if (Dialogs.Show(this, "Delete the project \"" + editingProject.Name + "\" and its reference files? Chats that used it are kept.", "Delete project", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Projects.Delete(editingProject.Id);
        if (activeProjectId == editingProject.Id) activeProjectId = null;
        editingProject = null; LoadProjectsPage(); RefreshChatProjects();
    }
    private void AddProjectFilesClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is null) return;
        var picker = new OpenFileDialog { Multiselect = true, CheckFileExists = true, Title = "Add reference files", Filter = "Text and code files|" + string.Join(";", ChatAttachment.TextExtensions.Select(x => "*" + x)) };
        if (picker.ShowDialog(this) != true) return;
        var problems = new List<string>();
        foreach (var path in picker.FileNames)
            try { Projects.AddFile(editingProject, ChatAttachment.FromFile(path)); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { problems.Add(ex.Message); }
        ShowProject(Projects.Get(editingProject.Id));
        ProjectStatus.Text = problems.Count == 0 ? "Files added." : string.Join("\n", problems);
    }
    private void RemoveProjectFileClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is null || ProjectFilesList.SelectedItem is not string name) return;
        Projects.RemoveFile(editingProject, name); ShowProject(Projects.Get(editingProject.Id));
    }
    private async void ChatInProjectClick(object sender, RoutedEventArgs e)
    {
        if (editingProject is not { } project || chatBusy) return;
        if (pendingAttachments.Count != 0 || !string.IsNullOrWhiteSpace(draftText))
        { ProjectStatus.Text = "Clear or send the current chat draft before opening another project."; return; }
        SaveProjectClick(sender, e);
        await NewChatAsync(); activeProjectId = project.Id; RefreshChatProjects();
        await NavigateAsync("Chat");
    }

    // ---- Memory page -----------------------------------------------------------------------------
    internal void LoadMemoryPage()
    {
        MemoryEnabledSwitch.IsChecked = app.Settings.MemoryEnabled;
        MemoryList.ItemsSource = Memory.Load();
    }
    private void MemoryEnabledClick(object sender, RoutedEventArgs e) { app.Settings.MemoryEnabled = MemoryEnabledSwitch.IsChecked == true; app.Save(); }
    private void AddMemoryClick(object sender, RoutedEventArgs e)
    {
        try { Memory.Add(NewMemoryBox.Text); NewMemoryBox.Clear(); LoadMemoryPage(); MemoryStatus.Text = app.Settings.MemoryEnabled ? "Remembered." : "Remembered. Turn on Use memory in chats for models to see it."; }
        catch (ArgumentException ex) { MemoryStatus.Text = ex.Message; }
    }
    private void ForgetMemoryClick(object sender, RoutedEventArgs e) { if (MemoryList.SelectedItem is MemoryItem item) { Memory.Remove(item.Id); LoadMemoryPage(); } }
    private void ForgetAllMemoryClick(object sender, RoutedEventArgs e)
    {
        if (Dialogs.Show(this, "Forget everything in memory? This can't be undone.", "Memory", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Memory.Save([]); LoadMemoryPage();
    }
    /// <summary>"Remember" on a chat message: opens Memory with the text ready to edit and save.</summary>
    internal async Task RememberFromChatAsync(string text)
    {
        var trimmed = text.Trim(); if (trimmed.Length > 500) trimmed = trimmed[..500];
        await NavigateAsync("Memory"); NewMemoryBox.Text = trimmed; NewMemoryBox.Focus(); NewMemoryBox.CaretIndex = NewMemoryBox.Text.Length;
        MemoryStatus.Text = "Edit it down to the fact worth remembering, then press Remember.";
    }
}
