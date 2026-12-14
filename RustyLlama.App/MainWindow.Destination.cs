namespace RustyLlama;

public partial class MainWindow
{
    private readonly DestinationConsent chatDestination = new();
    private ChatDestination? reviewSavedContextFor;

    private void ResetDestinationReview()
    {
        chatDestination.Reset();
        reviewSavedContextFor = null;
    }
    private enum RemoteSendChoice { Cancel, StartFresh, DraftAndTurns, IncludeSaved }

    internal ChatDestination CurrentDestination()
    {
        if (SelectedExternalModel is { } external)
        {
            var label = Uri.TryCreate(external.Endpoint, UriKind.Absolute, out var uri) ? uri.Authority : "configured endpoint";
            return new("connected", DestinationIdentity(external.Engine.ToString(), external.Id, external.Endpoint, external.Model, external.ProtectedCredential),
                "connected server " + label + " (" + external.Model + ")");
        }
        if (SelectedCloudModel is { } cloud)
            return new("cloud", DestinationIdentity(cloud.Provider.ToString(), cloud.Id, CloudKeys.Get(cloud.Provider)), $"{cloud.Provider} ({cloud.Label})");
        return ChatDestination.Managed;
    }

    private static string DestinationIdentity(params string?[] parts) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(parts)));

    internal bool ProjectDestinationAllowed(string? projectId, ChatDestination destination) =>
        ProjectDestinationPolicy.Allows(projectId, !destination.IsRemote || projectId is null ? null : Projects.Get(projectId), destination);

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
