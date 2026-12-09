using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Хранит только refresh-токен Steam, зашифрованный DPAPI для текущего пользователя Windows.
/// Пароль не сохраняется никогда.
/// </summary>
public sealed class CredentialStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SteamWorkshopBrowser.v1");
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly object _sync = new();

    public CredentialStore(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
    }

    public SteamCredentials? Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_paths.CredentialsFile))
                {
                    return null;
                }

                var encrypted = File.ReadAllBytes(_paths.CredentialsFile);
                var plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(plain);
                var credentials = JsonSerializer.Deserialize<SteamCredentials>(json);
                return credentials is { SteamId: > 0, RefreshToken.Length: > 0 } ? credentials : null;
            }
            catch (Exception ex)
            {
                _log.Warn("Не удалось расшифровать сохранённый токен Steam: " + ex.Message);
                return null;
            }
        }
    }

    public void Save(SteamCredentials credentials)
    {
        lock (_sync)
        {
            try
            {
                var json = JsonSerializer.Serialize(credentials);
                var plain = Encoding.UTF8.GetBytes(json);
                var encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                var temp = _paths.CredentialsFile + ".tmp";
                File.WriteAllBytes(temp, encrypted);
                File.Move(temp, _paths.CredentialsFile, true);
            }
            catch (Exception ex)
            {
                _log.Error("Не удалось сохранить токен Steam", ex);
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_paths.CredentialsFile))
                {
                    File.Delete(_paths.CredentialsFile);
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Не удалось удалить сохранённый токен Steam: " + ex.Message);
            }
        }
    }
}
