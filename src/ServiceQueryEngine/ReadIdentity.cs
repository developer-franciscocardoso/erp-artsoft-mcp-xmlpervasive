using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace ServiceQueryEngine;

public static class ReadIdentity
{
    private static readonly byte[] ProcessKey = RandomNumberGenerator.GetBytes(32);

    public static string CredentialStamp(ReadConnection connection)
    {
        var text = ReadJson.Write(new
        {
            username = Environment.GetEnvironmentVariable(connection.UsernameVariable),
            password = Environment.GetEnvironmentVariable(connection.PasswordVariable)
        });
        return Convert.ToHexStringLower(HMACSHA256.HashData(ProcessKey,
            Encoding.UTF8.GetBytes(text)));
    }

    public static string TargetStamp(string dsn)
    {
        if (!OperatingSystem.IsWindows()) { return "unsupported-platform"; }
        var values = new SortedDictionary<string, string?>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry32);
            using var key = root.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI\" + dsn);
            values[hive + ":exists"] = (key != null).ToString();
            foreach (var name in new[] { "Driver", "DBQ", "ServerName",
                "ServerDSN", "Server", "Database", "Host", "Port", "TCPPort",
                "OpenMode", "DBName" })
            {
                values[hive + ":" + name] = key?.GetValue(name)?.ToString();
            }
        }
        return ReadJson.Hash(values);
    }
}
