using System;
using System.ComponentModel;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static class DomainLogin
{
    internal const string Domain = "SAD.UM.AC.IR";
    private static readonly string Backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkInternetV3", "previous-domain-credential.bin");
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        internal uint Flags, Type;
        internal string TargetName, Comment;
        internal System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        internal uint BlobSize;
        internal IntPtr Blob;
        internal uint Persist, AttributeCount;
        internal IntPtr Attributes;
        internal string TargetAlias, UserName;
    }
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Read(string target, uint type, uint flags, out IntPtr value);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Write(ref Credential value, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Delete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] private static extern void CredFree(IntPtr value);
    internal static NetworkCredential Parse(string username, string password)
    {
        int slash = username.IndexOf('\\');
        return slash >= 0 ? new NetworkCredential(username.Substring(slash + 1), password, username.Substring(0, slash))
            : username.Contains("@") ? new NetworkCredential(username, password) : new NetworkCredential(username, password, Domain);
    }
    internal static void Authenticate(string username, string password)
    {
        using (LdapConnection connection = new LdapConnection(new LdapDirectoryIdentifier(Domain), Parse(username, password), AuthType.Negotiate))
        {
            connection.Timeout = TimeSpan.FromSeconds(12);
            connection.SessionOptions.ProtocolVersion = 3;
            connection.SessionOptions.Signing = true; connection.SessionOptions.Sealing = true;
            try { connection.Bind(); }
            catch (Exception ex) { throw new InvalidOperationException("Work-domain login failed. Check your account and connect to the work network. " + ex.Message); }
        }
    }
    internal static void Save(string username, string password)
    {
        IntPtr existing;
        if (!File.Exists(Backup))
        {
            byte[] clear;
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                if (Read(Domain, 2, 0, out existing))
                {
                    try
                    {
                        Credential old = (Credential)Marshal.PtrToStructure(existing, typeof(Credential));
                        if (old.AttributeCount != 0) throw new InvalidOperationException("An existing domain credential has custom attributes. It has been preserved; version 3 cannot replace it safely.");
                        writer.Write(true); writer.Write(old.Flags); writer.Write(old.Persist);
                        writer.Write(old.UserName ?? ""); writer.Write(old.Comment ?? ""); writer.Write(old.TargetAlias ?? "");
                        byte[] blob = new byte[old.BlobSize]; Marshal.Copy(old.Blob, blob, 0, blob.Length);
                        writer.Write(blob.Length); writer.Write(blob); Array.Clear(blob, 0, blob.Length);
                    }
                    finally { CredFree(existing); }
                }
                else { int code = Marshal.GetLastWin32Error(); if (code != 1168) throw new Win32Exception(code); writer.Write(false); }
                clear = stream.ToArray();
            }
            try { Directory.CreateDirectory(Path.GetDirectoryName(Backup)); File.WriteAllBytes(Backup, ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }
        Credential value = new Credential { Type = 2, TargetName = Domain, UserName = username.Contains("\\") || username.Contains("@") ? username : Domain + "\\" + username, Persist = 2 };
        byte[] bytes = Encoding.Unicode.GetBytes(password);
        try { WriteBlob(ref value, bytes); }
        finally { Array.Clear(bytes, 0, bytes.Length); }
    }
    private static void WriteBlob(ref Credential value, byte[] bytes)
    {
        value.BlobSize = (uint)bytes.Length; value.Blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try { Marshal.Copy(bytes, 0, value.Blob, bytes.Length); if (!Write(ref value, 0)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        finally { for (int i = 0; i < bytes.Length; i++) Marshal.WriteByte(value.Blob, i, 0); Marshal.FreeHGlobal(value.Blob); }
    }
    internal static void Restore()
    {
        if (!File.Exists(Backup)) return;
        byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(Backup), null, DataProtectionScope.CurrentUser);
        try
        {
            using (BinaryReader reader = new BinaryReader(new MemoryStream(clear)))
            {
                if (reader.ReadBoolean())
                {
                    Credential value = new Credential { Type = 2, TargetName = Domain, Flags = reader.ReadUInt32(), Persist = reader.ReadUInt32(), UserName = reader.ReadString(), Comment = reader.ReadString(), TargetAlias = reader.ReadString() };
                    byte[] bytes = reader.ReadBytes(reader.ReadInt32());
                    try { WriteBlob(ref value, bytes); } finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                else if (!Delete(Domain, 2, 0) && Marshal.GetLastWin32Error() != 1168) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            File.Delete(Backup);
        }
        finally { Array.Clear(clear, 0, clear.Length); }
    }
}
