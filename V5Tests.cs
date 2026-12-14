using System;
using System.IO;
using System.Text;
internal static class V5Tests
{
    internal static void Run(string folder)
    {
        try {
            CredentialStore.DirectoryOverride=Path.GetFullPath(folder); Directory.CreateDirectory(folder);
            CredentialStore.Forget(); if(CredentialStore.Load()!=null) throw new Exception("Empty store failed");
            const string user="synthetic-user-'安全"; const string password="synthetic-secret-!123";
            CredentialStore.Save(user,password); string[] saved=CredentialStore.Load();
            if(saved[0]!=user || saved[1]!=password) throw new Exception("Credential round trip failed");
            string database=Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder,"credentials.db")));
            if(database.Contains("synthetic-user") || database.Contains(password)) throw new Exception("Plaintext found");
            CredentialStore.Save("replacement","new-secret"); if(CredentialStore.Load()[0]!="replacement") throw new Exception("Replace failed");
            CredentialStore.Save("internet-user","internet-secret",true);
            if(CredentialStore.Load()[0]!="replacement" || CredentialStore.Load(true)[0]!="internet-user") throw new Exception("Separate logins overlapped");
            CredentialStore.Forget(); if(CredentialStore.Load()!=null) throw new Exception("Forget failed");
            if(CredentialStore.Load(true)[0]!="internet-user") throw new Exception("Forgetting SARI removed the internet login");
            CredentialStore.Forget(true); if(CredentialStore.Load(true)!=null) throw new Exception("Forget internet login failed");
            if (!NasShares.IsTransient(53) || !NasShares.IsTransient(1231)
                || NasShares.IsTransient(5) || NasShares.IsTransient(86)
                || NasShares.IsTransient(1219) || NasShares.IsTransient(1326))
                throw new Exception("NAS retry error classification failed");
#if REGULAR && !LOCAL_BUILD
            byte[] manifest=File.ReadAllBytes(Path.Combine(folder,"update.json")); byte[] signature=File.ReadAllBytes(Path.Combine(folder,"update.sig"));
            UpdateManifest update=RegularUpdater.Verify(manifest,signature);
            string bundle=System.Reflection.Assembly.GetExecutingAssembly().Location;
            RegularUpdater.VerifyBundle(bundle);
            byte[] damaged=File.ReadAllBytes(bundle); damaged[100]^=1;
            string bad=Path.Combine(folder,"tampered.exe"); File.WriteAllBytes(bad,damaged);
            bool invalidBundle=false; try { RegularUpdater.VerifyBundle(bad); } catch(InvalidDataException) { invalidBundle=true; }
            if(!invalidBundle) throw new Exception("Tampered executable accepted");
            damaged=File.ReadAllBytes(bundle); damaged[damaged.Length-1]^=1; File.WriteAllBytes(bad,damaged);
            invalidBundle=false; try { RegularUpdater.VerifyBundle(bad); } catch(InvalidDataException) { invalidBundle=true; }
            if(!invalidBundle) throw new Exception("Tampered signed footer accepted");
            manifest[0]^=1; bool rejected=false; try { RegularUpdater.Verify(manifest,signature); } catch(System.IO.InvalidDataException) { rejected=true; }
            if(!rejected) throw new Exception("Tampered manifest accepted"); manifest[0]^=1;
            signature[0]^=1; rejected=false; try { RegularUpdater.Verify(manifest,signature); } catch(System.IO.InvalidDataException) { rejected=true; }
            if(!rejected) throw new Exception("Tampered signature accepted");
            string stage=Path.Combine(folder,"Install test 'quoted","new.exe"), target=Path.Combine(folder,"Install test 'quoted","app.exe");
            if(File.Exists(stage)) File.WriteAllText(Path.Combine(folder,"install-test.ps1"),RegularUpdater.BuildInstallScript(target,stage,RegularUpdater.Hash(stage),Int32.MaxValue));
#endif
            File.WriteAllText(Path.Combine(folder,"test-result.txt"),"PASS: separate encrypted logins, round trip, replace, forget, NAS retry classification. No live network or backup operations performed.");
        } catch(Exception ex) { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder,"test-result.txt"),"FAIL: "+ex); Environment.ExitCode=1; }
    }
}
