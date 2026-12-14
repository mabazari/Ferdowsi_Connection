using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal static class NasShares
{
    private const string Server = @"\\Sari-nas2.SAD.UM.AC.IR\";
    private const int NotConnected = 2250, ConnectionUnavailable = 1201;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetworkResource
    {
        internal int Scope, Type, DisplayType, Usage;
        internal string LocalName, RemoteName, Comment, Provider;
    }

    [DllImport("mpr.dll", EntryPoint = "WNetGetConnectionW", CharSet = CharSet.Unicode)]
    private static extern int GetConnection(string drive, StringBuilder remoteName, ref int length);

    [DllImport("mpr.dll", EntryPoint = "WNetAddConnection2W", CharSet = CharSet.Unicode)]
    private static extern int AddConnection(ref NetworkResource resource, string password, string username, int flags);

    [DllImport("mpr.dll", EntryPoint = "WNetCancelConnection2W", CharSet = CharSet.Unicode)]
    private static extern int CancelConnection(string drive, int flags, bool force);

    internal static void Disconnect(string drive, string share)
    {
        int error;
        string existing = GetMappedPath(drive, out error);
        if (!String.Equals(existing, Server + share, StringComparison.OrdinalIgnoreCase)) return;
        const int UpdateProfile = 1;
        error = CancelConnection(drive, UpdateProfile, false);
        if (error != 0 && error != NotConnected) throw new Win32Exception(error);
    }

    internal static void Connect(string drive, string share, NetworkCredential credential)
    {
        string path = Server + share;
        string username = String.IsNullOrEmpty(credential.Domain)
            ? credential.UserName : credential.Domain + "\\" + credential.UserName;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                ConnectOnce(drive, path, username, credential.Password);
                return;
            }
            catch (Win32Exception ex)
            {
                if (attempt == 30 || !IsTransient(ex.NativeErrorCode))
                    throw;
                Thread.Sleep(TimeSpan.FromSeconds(10));
            }
            catch (IOException ex)
            {
                if (attempt == 30 || !IsTransient(ex.HResult & 0xffff))
                    throw;
                Thread.Sleep(TimeSpan.FromSeconds(10));
            }
        }
    }

    internal static bool IsTransient(int error)
    {
        switch (error)
        {
            case 51: case 53: case 54: case 55: case 59: case 64:
            case 121: case 1201: case 1222: case 1231: case 1232: case 1236: case 1460:
                return true;
            default:
                return false;
        }
    }

    private static string GetMappedPath(string drive, out int error)
    {
        var remote = new StringBuilder(32768);
        int length = remote.Capacity;
        error = GetConnection(drive, remote, ref length);
        if (error != 0 && error != NotConnected && error != ConnectionUnavailable)
            throw new Win32Exception(error);

        string existing = remote.ToString();
        if (error != 0 && existing.Length == 0)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Network\" + drive[0]))
            {
                if (key != null)
                    existing = key.GetValue("RemotePath", "") as string ?? "";
            }
        }
        return existing;
    }

    private static void ConnectOnce(string drive, string path, string username, string password)
    {
        int error;
        string existing = GetMappedPath(drive, out error);
        if (existing.Length > 0 && !String.Equals(existing, path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(drive + " is already assigned to " + existing + ".");

        if (error != 0)
        {
            var resource = new NetworkResource { Type = 1, LocalName = drive, RemoteName = path };
            const int UpdateProfile = 1;
            error = AddConnection(ref resource, password, username, UpdateProfile);
            if (error != 0)
                throw new Win32Exception(error);
        }

        using (var entries = Directory.EnumerateFileSystemEntries(drive + "\\").GetEnumerator())
            entries.MoveNext();
    }
}
