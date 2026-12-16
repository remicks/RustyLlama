namespace RustyLlama;

public partial class MainWindow
{
    private readonly DestinationConsent chatDestination = new();
    private ChatDestination? reviewSavedContextFor;
    /// <summary>The destination already told, in this chat, that saved context was left out of its requests.</summary>
    private ChatDestination? heldBackNoticeFor;

    private void ResetDestinationReview()
    {
        chatDestination.Reset();
        reviewSavedContextFor = null; heldBackNoticeFor = null;
    }
    private enum RemoteSendChoice { Cancel, StartFresh, DraftAndTurns, IncludeSaved }

    /// <summary>The selected destination. Its identity holds no key or credential, so this never reads or decrypts a key;
    /// <see cref="ChatDestination.Credential"/> still changes when the key or credential is saved again, which asks for review again.</summary>
    internal ChatDestination CurrentDestination()
    {
        if (SelectedExternalModel is { } external)
        {
            var label = Uri.TryCreate(external.Endpoint, UriKind.Absolute, out var uri) ? uri.Authority : "configured endpoint";
            return new("connected", ChatDestination.StableIdentity(external.Engine.ToString(), external.Id, external.Endpoint, external.Model),
                "connected server " + label + " (" + external.Model + ")", CredentialStamp(external.ProtectedCredential));
        }
        if (SelectedCloudModel is { } cloud)
            return new("cloud", ChatDestination.StableIdentity(cloud.Provider.ToString(), cloud.Id), $"{cloud.Provider} ({cloud.Label})", CloudKeys.Revision());
        return ChatDestination.Managed;
    }
    /// <summary>In memory only: tells a re-saved credential apart without keeping the encrypted blob itself.</summary>
    private static string CredentialStamp(string? protectedCredential) =>
        protectedCredential is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(protectedCredential)));
    /// <summary>The selected destination's identity in the format older project rules used, which needs the key. Only read when such a rule exists.</summary>
    private string? LegacyDestinationIdentity(ChatDestination destination)
    {
        var current = CurrentDestination();
        if (current.Kind != destination.Kind || current.Identity != destination.Identity) return null;
        if (SelectedExternalModel is { } external)
            return ChatDestination.LegacyIdentity(external.Engine.ToString(), external.Id, external.Endpoint, external.Model, external.ProtectedCredential);
        if (SelectedCloudModel is { } cloud)
            return ChatDestination.LegacyIdentity(cloud.Provider.ToString(), cloud.Id, CloudKeys.Get(cloud.Provider));
        return null;
    }

    internal bool ProjectDestinationAllowed(string? projectId, ChatDestination destination)
    {
        if (!destination.IsRemote || projectId is null) return true;
        var project = Projects.Get(projectId);
        if (ProjectDestinationPolicy.Allows(projectId, project, destination)) return true;
        // A rule from RustyLlama 1.0.0 or earlier was tied to the key: move it to the stable identity once, while the key still matches.
        if (project is null || !ProjectDestinationPolicy.HasLegacyRule(project, destination.Kind) ||
            LegacyDestinationIdentity(destination) is not { } legacy || !ProjectDestinationPolicy.MigrateLegacy(project, destination, legacy)) return false;
        try { Projects.Save(project); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { app.Server.Log("Project destination rule could not be updated: " + ex.GetType().Name); }
        return ProjectDestinationPolicy.Allows(projectId, project, destination);
    }
    /// <summary>Why the project refused the destination, in words the user can act on.</summary>
    internal string ProjectDestinationProblem(string? projectId, ChatDestination destination) =>
        projectId is not null && ProjectDestinationPolicy.HasLegacyRule(Projects.Get(projectId), destination.Kind)
            ? "This project does not allow the selected destination. Its older rules were tied to an API key or credential, so a rule saved before the key changed no longer matches: allow the destination again on the Projects page."
            : "This project does not allow the selected destination. Choose the managed model or review the project destination rules.";

    private RemoteSendChoice ReviewRemoteSend(ChatDestination destination, OutgoingContext preview)
    {
        if (app.IsUiTest) return RemoteSendChoice.Cancel;
        new ContextPreviewWindow(preview) { Owner = this }.ShowDialog();
        var answer = Dialogs.Show(this, "Send to " + destination.Display + "?\n\nYes continues with the draft and eligible turns and attachments. No starts a new chat and keeps the draft unsent. Cancel does not send anything.", "Review remote chat destination", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.No) return RemoteSendChoice.StartFresh;
        if (answer != MessageBoxResult.Yes) return RemoteSendChoice.Cancel;
        if (preview.Prompt.Memory.Count > 0 || preview.Prompt.ProjectName is not null)
        {
            var share = Dialogs.Show(this, "Also share the saved memory and project context shown in the preview with this destination for this request only?", "Share saved context", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (share == MessageBoxResult.Yes) return RemoteSendChoice.IncludeSaved;
        }
        return RemoteSendChoice.DraftAndTurns;
    }
}
