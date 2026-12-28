using System.Security.AccessControl;
using System.Security.Principal;
using RustyLlama;

internal static class SessionKeySecurityTests
{
    // ACL objects returned by GetAccessControl may have no modified flags; reapply the captured
    // descriptor explicitly so this fixture actually restores the original access section.
    private static void Restore(DirectoryInfo folder, DirectorySecurity saved)
    {
        var restore = new DirectorySecurity();
        restore.SetSecurityDescriptorSddlForm(saved.GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
        folder.SetAccessControl(restore);
    }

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

        // Managed discovery must itself use a protected file, even if per-directory ACL later changes.
        await using (var managed = new ModelServer(store,false,true))
        {
            var statusAcl = new FileInfo(store.StatusPath).GetAccessControl(AccessControlSections.Access);
            var before = File.ReadAllBytes(store.StatusPath);
            check(statusAcl.AreAccessRulesProtected && before.Length > 0, "Managed discovery is atomically written with a protected file ACL");
            var downgraded = folder.GetAccessControl(AccessControlSections.Access);
            downgraded.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),FileSystemRights.ReadAndExecute,AccessControlType.Allow));
            folder.SetAccessControl(downgraded);
            try
            {
                await managed.SetGamingModeAsync(false);
                check(managed.ManagedRestartRequired && File.ReadAllBytes(store.StatusPath).SequenceEqual(before)
                    && new FileInfo(store.StatusPath).GetAccessControl(AccessControlSections.Access).AreAccessRulesProtected,
                    "Managed ACL downgrade blocks admission and does not overwrite prior protected discovery");
            }
            finally { Restore(folder,original); }
        }
        var imageRoot = ManagedPngVerifier.EnsureOutputRoot(root);
        var imageInfo = new DirectoryInfo(imageRoot);
        var imageAcl = imageInfo.GetAccessControl(AccessControlSections.Access);
        var prompt = Path.Combine(imageRoot,"synthetic-prompt.txt");
        using (var stream = ProfileStore.CreatePrivateFile(prompt))
        {
            stream.Write("fixture-only"u8);
            check(stream.GetAccessControl().AreAccessRulesProtected,"Managed prompt file ACL is protected on its exact open handle before content");
        }
        File.Delete(prompt);
        var broadImage = imageInfo.GetAccessControl(AccessControlSections.Access);
        broadImage.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),FileSystemRights.ReadAndExecute,AccessControlType.Allow));
        imageInfo.SetAccessControl(broadImage);
        try
        {
            bool outputRefused=false;
            try { _=ManagedPngVerifier.EnsureOutputRoot(root); } catch(PrivateSessionStorageException){outputRefused=true;}
            var model=Path.Combine(root,"inert-image.safetensors");File.WriteAllText(model,"fixture");
            var profile=new ImageProfile { Executable=Environment.ProcessPath!,Model=model,Backend="CPU" };
            bool promptRefused=false;
            try { _=await new ImageGenerator().GenerateAsync(profile,new ImageRequest("no-write",512,512,1,1),imageRoot,default,true); }
            catch(PrivateSessionStorageException){promptRefused=true;}
            check(outputRefused && promptRefused && Directory.EnumerateFileSystemEntries(imageRoot).Count()==0,
                "Broad managed image root refuses before creating run/prompt files or launching fake runtime");
        }
        finally { Restore(imageInfo,imageAcl); }

        // The native Images page is also subject to private-prompt storage when managed jobs are enabled.
        var nativeRoot = Path.Combine(root,"Images");Directory.CreateDirectory(nativeRoot);
        var nativeInfo=new DirectoryInfo(nativeRoot);var nativeAcl=nativeInfo.GetAccessControl(AccessControlSections.Access);
        var broadNative=nativeInfo.GetAccessControl(AccessControlSections.Access);
        broadNative.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),FileSystemRights.ReadAndExecute,AccessControlType.Allow));
        nativeInfo.SetAccessControl(broadNative);
        try
        {
            await using var managed = new ModelServer(store,false,true);
            var profile = new ImageProfile { Executable=Environment.ProcessPath!,Model=Path.Combine(root,"inert-image.safetensors"),Backend="CPU" };
            bool nativeRefused=false;
            try { _=await managed.GenerateImageAsync(profile,new ImageRequest("no-write",512,512,1,1),default); }
            catch(PrivateSessionStorageException){nativeRefused=true;}
            check(nativeRefused && !managed.ImageBusy && !Directory.EnumerateFileSystemEntries(nativeRoot).Any(),
                "Managed native Images path also refuses broad ACLs before writing prompt or launching runtime");
        }
        finally { Restore(nativeInfo,nativeAcl); }

        // Deliberately broaden only this throwaway folder; no real profile or credentials exist here.
        var broad = folder.GetAccessControl(AccessControlSections.Access);
        broad.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        folder.SetAccessControl(broad);
        try
        {
            var previous = File.ReadAllBytes(store.StatusPath);
            bool hostRefused=false;
            try { await using var unsafeHost = new ModelServer(store,false,true); }
            catch(PrivateSessionStorageException){hostRefused=true;}
            check(hostRefused && File.ReadAllBytes(store.StatusPath).SequenceEqual(previous),"Insecure managed folder refuses host before opening a broker or writing discovery");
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
        finally { Restore(folder,original); }
    }
}
