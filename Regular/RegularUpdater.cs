using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class UpdateManifest
{
    public string version { get; set; }
    public string tag { get; set; }
    public string sha256 { get; set; }
    public long size { get; set; }
}
internal static class RegularUpdater
{
    private const string Repository = "https://github.com/FarzadAziziZade/Work-Internet-Regular";
    private const string Asset = "WorkNetworkApp-V7-Regular.exe";
    private sealed class Client : WebClient
    {
        internal Client() { Headers[HttpRequestHeader.UserAgent]="WorkInternet-Regular/6"; }
        protected override WebRequest GetWebRequest(Uri address) { WebRequest request=base.GetWebRequest(address); request.Timeout=30000; return request; }
    }
    internal static UpdateManifest Verify(byte[] manifest,byte[] signature)
    {
        if(manifest.Length>16384 || signature.Length>1024) throw new InvalidDataException("Invalid update metadata size.");
        string key; using(StreamReader r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("update-public.xml"))) key=r.ReadToEnd();
        using(RSACryptoServiceProvider rsa=new RSACryptoServiceProvider()) {
            rsa.PersistKeyInCsp=false; rsa.FromXmlString(key);
            if(!rsa.VerifyData(manifest,"SHA256",signature)) throw new InvalidDataException("Update signature is invalid. The update was rejected.");
        }
        UpdateManifest m=new JavaScriptSerializer().Deserialize<UpdateManifest>(Encoding.UTF8.GetString(manifest)); Version version;
        if(m==null || !Version.TryParse(m.version,out version) || !Regex.IsMatch(m.tag ?? "",@"^v[0-9]+\.[0-9]+\.[0-9]+$") || m.tag!="v"+version.ToString(3) || !Regex.IsMatch(m.sha256 ?? "",@"^[a-f0-9]{64}$") || m.size<1024 || m.size>52428800) throw new InvalidDataException("Invalid update manifest.");
        return m;
    }
    internal static string Hash(string file) { using(SHA256 sha=SHA256.Create()) using(FileStream s=File.OpenRead(file)) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-","").ToLowerInvariant(); }
    internal static UpdateManifest VerifyBundle(string file)
    {
        byte[] bytes=File.ReadAllBytes(file);
        if(bytes.Length<24 || bytes.Length>52446208) throw new InvalidDataException("Invalid update size.");
        int footer=bytes.Length-24;
        if(Encoding.ASCII.GetString(bytes,footer+8,16)!="WI5SIGNEDUPDATE!") throw new InvalidDataException("Missing signed update information.");
        int manifestSize=BitConverter.ToInt32(bytes,footer), signatureSize=BitConverter.ToInt32(bytes,footer+4);
        if(manifestSize<1 || manifestSize>16384 || signatureSize<1 || signatureSize>1024 || manifestSize+signatureSize>footer) throw new InvalidDataException("Invalid update signature layout.");
        int payloadSize=footer-manifestSize-signatureSize;
        byte[] manifest=new byte[manifestSize], signature=new byte[signatureSize];
        Array.Copy(bytes,payloadSize,manifest,0,manifestSize); Array.Copy(bytes,payloadSize+manifestSize,signature,0,signatureSize);
        UpdateManifest m=Verify(manifest,signature);
        string hash; using(SHA256 sha=SHA256.Create()) hash=BitConverter.ToString(sha.ComputeHash(bytes,0,payloadSize)).Replace("-","").ToLowerInvariant();
        if(m.size!=payloadSize || m.sha256!=hash) throw new InvalidDataException("Downloaded EXE failed signed integrity verification.");
        AssemblyName identity=AssemblyName.GetAssemblyName(file);
        if(identity.Version!=new Version(m.version) || identity.Name!="WorkNetworkApp-V7-Regular") throw new InvalidDataException("The download is not the expected Regular app.");
        return m;
    }
    private static string Quote(string value) { return "'"+value.Replace("'","''")+"'"; }
    private static string T(Form owner,string en,string fa) { InternetForm form=owner as InternetForm; return form==null?en:form.Translate(en,fa); }
    internal static async Task Run(Form owner)
    {
        string target=Assembly.GetExecutingAssembly().Location;
        string stage=Path.Combine(Path.GetDirectoryName(target),".regular-update-"+Guid.NewGuid().ToString("N")+".exe");
        // Stage beside the EXE so replacement is atomic. A read-only folder produces a clear error.
        try {
            UpdateManifest m=await Task.Run(() => { using(Client c=new Client()) c.DownloadFile(Repository+"/releases/latest/download/"+Asset,stage); return VerifyBundle(stage); });
            if(new Version(m.version)<=Assembly.GetExecutingAssembly().GetName().Version) { File.Delete(stage); DarkDialog.Show(owner,T(owner,"You already have the latest Regular version.","نسخهٔ معمولی شما به‌روز است."),T(owner,"Regular updates","به‌روزرسانی نسخهٔ معمولی")); return; }
            if(DarkDialog.Show(owner,T(owner,"Install Regular version "+m.version+"? The app will close and restart. Your saved login stays on this device.","نسخهٔ "+m.version+" نصب شود؟ برنامه بسته و دوباره اجرا می‌شود. اطلاعات ورود ذخیره‌شده حفظ می‌شود."),T(owner,"Regular updates","به‌روزرسانی نسخهٔ معمولی"),MessageBoxButtons.YesNo,MessageBoxIcon.Information)!=DialogResult.Yes) { File.Delete(stage); return; }
            string script=BuildInstallScript(target,stage,Hash(stage),Process.GetCurrentProcess().Id);
            ProcessStartInfo info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell\\v1.0\\powershell.exe"),"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) { UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden };
            using(Process process=Process.Start(info)) { }
            owner.FormClosing += delegate(object sender,FormClosingEventArgs e) { e.Cancel=false; };
            owner.Close();
        } catch { if(File.Exists(stage)) File.Delete(stage); throw; }
    }
    internal static string BuildInstallScript(string target,string stage,string hash,int pid)
    {
        string backup=target+".previous";
        return "$ErrorActionPreference='Stop'; $target="+Quote(target)+"; $stage="+Quote(stage)+"; $backup="+Quote(backup)+"; $replaced=$false; try { "
            +"$old=Get-Process -Id "+pid+" -ErrorAction SilentlyContinue; if($old){if(-not $old.WaitForExit(90000)){throw 'The app did not close.'}}; "
            +"if((Get-FileHash -LiteralPath $stage -Algorithm SHA256).Hash.ToLowerInvariant() -ne "+Quote(hash)+"){throw 'Update hash changed.'}; "
            +"[IO.File]::Replace($stage,$target,$backup,$true); $replaced=$true; Start-Process -FilePath $target -WindowStyle Hidden; "
            +"} catch { if($replaced -and (Test-Path -LiteralPath $backup)){[IO.File]::Copy($backup,$target,$true)}; "
            +"Add-Type -AssemblyName System.Windows.Forms; [Windows.Forms.MessageBox]::Show('Update failed. The previous app was preserved. '+$_.Exception.Message,'Regular update'); "
            +"} finally { if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Force} }";
    }
}
