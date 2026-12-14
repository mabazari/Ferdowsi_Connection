using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

internal static class CredentialStore
{
    internal static string DirectoryOverride; // Synthetic tests only; no command-line override in normal use.
    internal static string Root { get { return DirectoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkInternetV5"); } }
    private static readonly byte[] Entropy = System.Text.Encoding.UTF8.GetBytes("WorkInternetV5/login/v1");
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl, CharSet=CharSet.Unicode)] private static extern int sqlite3_open16(string path, out IntPtr db);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl, CharSet=CharSet.Unicode)] private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_bind_blob(IntPtr statement, int index, byte[] data, int length, IntPtr destructor);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_blob(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr statement, int column);
    private static void Check(int code) { if (code != 0) throw new IOException("The protected login database is unavailable (SQLite " + code + ")."); }
    private static string Database(bool internet) { return Path.Combine(Root, internet ? "internet-credentials.db" : "credentials.db"); }
    private static IntPtr Open(bool internet)
    {
        Directory.CreateDirectory(Root);
        DirectorySecurity security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(Root).SetAccessControl(security);
        IntPtr db; int result=sqlite3_open16(Database(internet),out db);
        if (result!=0) { if(db!=IntPtr.Zero) sqlite3_close(db); Check(result); }
        try { Check(sqlite3_busy_timeout(db,5000)); Execute(db,"PRAGMA secure_delete=ON"); Execute(db,"CREATE TABLE IF NOT EXISTS login (id INTEGER PRIMARY KEY CHECK(id=1), protected BLOB NOT NULL)"); return db; }
        catch { sqlite3_close(db); throw; }
    }
    private static IntPtr Prepare(IntPtr db, string sql) { IntPtr s; Check(sqlite3_prepare16_v2(db,sql,-1,out s,IntPtr.Zero)); return s; }
    private static void Execute(IntPtr db,string sql) { IntPtr s=Prepare(db,sql); try { int code=sqlite3_step(s); if(code!=101 && code!=100) Check(code); } finally { sqlite3_finalize(s); } }
    internal static void Save(string username,string password,bool internet=false)
    {
        byte[] clear;
        using(MemoryStream stream=new MemoryStream()) { using(BinaryWriter writer=new BinaryWriter(stream)) { writer.Write(username); writer.Write(password); writer.Flush(); clear=stream.ToArray(); } }
        byte[] encrypted; try { encrypted=ProtectedData.Protect(clear,Entropy,DataProtectionScope.CurrentUser); } finally { Array.Clear(clear,0,clear.Length); }
        IntPtr db=Open(internet); try { IntPtr s=Prepare(db,"INSERT OR REPLACE INTO login(id,protected) VALUES(1,?)"); try { Check(sqlite3_bind_blob(s,1,encrypted,encrypted.Length,new IntPtr(-1))); int code=sqlite3_step(s); if(code!=101) Check(code); } finally { sqlite3_finalize(s); } } finally { sqlite3_close(db); }
    }
    internal static string[] Load(bool internet=false)
    {
        if(!File.Exists(Database(internet))) return null;
        IntPtr db=Open(internet); try { IntPtr s=Prepare(db,"SELECT protected FROM login WHERE id=1"); try {
            int code=sqlite3_step(s); if(code==101) return null; if(code!=100) Check(code);
            int size=sqlite3_column_bytes(s,0); if(size<1 || size>1048576) throw new IOException("Invalid protected login record.");
            byte[] bytes=new byte[size]; Marshal.Copy(sqlite3_column_blob(s,0),bytes,0,size);
            byte[] clear=ProtectedData.Unprotect(bytes,Entropy,DataProtectionScope.CurrentUser);
            try { using(BinaryReader reader=new BinaryReader(new MemoryStream(clear))) return new string[]{reader.ReadString(),reader.ReadString()}; } finally { Array.Clear(clear,0,clear.Length); }
        } finally { sqlite3_finalize(s); } } finally { sqlite3_close(db); }
    }
    internal static void Forget(bool internet=false) { if(!File.Exists(Database(internet))) return; IntPtr db=Open(internet); try { Execute(db,"DELETE FROM login"); Execute(db,"VACUUM"); } finally { sqlite3_close(db); } }
}
