using System.Security.AccessControl;
using System.Security.Principal;
using RustyLlama;

internal static class SessionKeySecurityTests
{
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        var store = new ProfileStore(root);
        var folder = new DirectoryInfo(root);
        var original = folder.GetAccessControl(AccessControlSections.Access);
        var path = store.CreatePrivateSessionKey("synthetic-key-only");
        try
        {
            var acl = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
            using var identity = WindowsIdentity.GetCurrent();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            check(acl.AreAccessRulesProtected && acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Allow).All(r => r.IdentityReference == identity.User || r.IdentityReference == system)
                && File.ReadAllText(path) == "synthetic-key-only", "New native session key has explicit user/SYSTEM ACL before plaintext");
        }
        finally { File.Delete(path); }

        // Deliberately broaden only this throwaway folder; no real profile or credentials exist here.
        var broad = folder.GetAccessControl(AccessControlSections.Access);
        broad.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        folder.SetAccessControl(broad);
        try
        {
            bool refused = false;
            try { _ = store.CreatePrivateSessionKey("must-not-be-written"); } catch (InvalidOperationException) { refused = true; }
            check(refused && Directory.GetFiles(root,"server-key-*.txt").Length==0, "Broad directory ACL refuses native plaintext key creation");
            var model = Path.Combine(root,"inert.gguf"); File.WriteAllText(model,"GGUF fixture");
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Test apphost unavailable");
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
            listener.Start(); var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            await using var server = new ModelServer(store);
            var profile = new ModelProfile { Name="ACL fixture", Executable=exe, Model=model, Runtime="llama.cpp", Acceleration="CPU", Port=port };
            refused=false;
            try { await server.StartAsync(profile); } catch (InvalidOperationException) { refused=true; }
            using var status = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.StatusPath));
            check(refused && !server.IsReady && server.Endpoint.Length==0 &&
                status.RootElement.GetProperty("processId").ValueKind == System.Text.Json.JsonValueKind.Null &&
                Directory.GetFiles(root,"server-key-*.txt").Length==0, "Native start fails closed before process launch when ACL cannot protect the key");
        }
        finally { folder.SetAccessControl(original); }
    }
}
