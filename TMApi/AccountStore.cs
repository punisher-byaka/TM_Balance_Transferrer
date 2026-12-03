using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace TMApi;

internal sealed record SavedAccount(string AccountName, string ApiKey, string PaymentPassword);

internal sealed class AccountStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TMApi", "accounts.dat");

    [SupportedOSPlatform("windows")]
    internal List<SavedAccount> Load()
    {
        if (File.Exists(path))
        {
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            try
            {
                return Deserialize(data);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        string legacyPath = Path.Combine(AppContext.BaseDirectory, "account_data.json");
        if (!File.Exists(legacyPath))
        {
            return [];
        }

        List<SavedAccount> accounts = Import(legacyPath);
        Save(accounts);
        return accounts;
    }

    [SupportedOSPlatform("windows")]
    internal void Save(IReadOnlyList<SavedAccount> accounts)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(accounts, JsonOptions);
        try
        {
            WriteAtomically(path, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    internal static List<SavedAccount> Import(string sourcePath) => Deserialize(File.ReadAllBytes(sourcePath));

    internal void Export(string destination, IReadOnlyList<SavedAccount> accounts)
    {
        if (string.Equals(Path.GetFullPath(destination), path, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Нельзя заменять файл хранилища.");
        }

        WriteAtomically(destination, JsonSerializer.SerializeToUtf8Bytes(accounts, JsonOptions));
    }

    private static List<SavedAccount> Deserialize(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            data = data[3..];
        }

        var accounts = JsonSerializer.Deserialize<List<SavedAccount?>>(data, JsonOptions);
        if (accounts is null || accounts.Any(account => account is null ||
            account.AccountName is null && account.ApiKey is null && account.PaymentPassword is null))
        {
            throw new JsonException("Ожидается список аккаунтов TMApi.");
        }

        return accounts.Select(account => new SavedAccount(
            account!.AccountName ?? "", account.ApiKey ?? "", account.PaymentPassword ?? "")).ToList();
    }

    private static void WriteAtomically(string destination, byte[] contents)
    {
        string directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(contents);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
