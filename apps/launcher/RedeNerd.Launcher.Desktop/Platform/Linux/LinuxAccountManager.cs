using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Accounts;
using RedeNerd.Launcher.Core.Application.Accounts;

namespace RedeNerd.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="IAccountManager"/>.
/// Persiste perfis offline em arquivo JSON local (~/.local/share/rede-nerd-launcher/accounts.json).
/// OAuth Microsoft (PKCE) não implementado nesta fase - lança PlatformUnsupported.
/// </summary>
public sealed class LinuxAccountManager : IAccountManager, IDisposable
{
    private readonly string _accountsFile;
    private readonly OfflineProfileFactory _factory;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private List<AccountProfile> _profiles = [];

    public LinuxAccountManager(IPathProvider pathProvider)
    {
        var dataRoot = pathProvider.InstancesDirectory;
        Directory.CreateDirectory(dataRoot);
        _accountsFile = Path.Combine(dataRoot, "accounts.json");
        _factory = new OfflineProfileFactory();
        LoadProfiles();
    }

    private void LoadProfiles()
    {
        if (!File.Exists(_accountsFile))
        {
            _profiles = [];
            return;
        }

        try
        {
            var json = File.ReadAllText(_accountsFile);
            var data = JsonSerializer.Deserialize<AccountStorage>(json);
            _profiles = data?.Profiles?.Select(ConvertToProfile).ToList() ?? [];
        }
        catch
        {
            _profiles = [];
        }
    }

    private void SaveProfiles()
    {
        var data = new AccountStorage
        {
            Profiles = _profiles.Select(ConvertToStored).ToList(),
        };
        var json = JsonSerializer.Serialize(data, _jsonOptions);
        File.WriteAllText(_accountsFile, json);
    }

    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private static AccountProfile ConvertToProfile(StoredProfile stored)
    {
        return new AccountProfile
        {
            Id = stored.Id,
            DisplayName = stored.DisplayName,
            Kind = Enum.Parse<AccountKind>(stored.Kind, true),
            Uuid = stored.Uuid,
            SkinUrl = stored.SkinUrl,
            CreatedAt = DateTimeOffset.Parse(stored.CreatedAt, System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    private static StoredProfile ConvertToStored(AccountProfile profile)
    {
        return new StoredProfile
        {
            Id = profile.Id,
            DisplayName = profile.DisplayName,
            Kind = profile.Kind.ToString(),
            Uuid = profile.Uuid,
            SkinUrl = profile.SkinUrl,
            CreatedAt = profile.CreatedAt?.ToString("o", System.Globalization.CultureInfo.InvariantCulture) ?? DateTimeOffset.UtcNow.ToString("o"),
        };
    }

    public async Task<IReadOnlyList<AccountProfile>> GetProfilesAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return _profiles.ToList().AsReadOnly();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AccountProfile?> GetActiveProfileAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return _profiles.FirstOrDefault();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AccountProfile> CreateOfflineProfileAsync(string playerName, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var profile = _factory.Create(playerName);
            _profiles.Add(profile);
            SaveProfiles();
            return profile;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AccountProfile> SignInMicrosoftAsync(CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException("Login Microsoft (PKCE) não implementado nesta fase.");
    }

    public async Task SelectAsync(string profileId, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var profile = _profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile == null)
            {
                throw new ArgumentException("Perfil não encontrado.", nameof(profileId));
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SignOutAsync(string profileId, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var profile = _profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile != null)
            {
                _profiles.Remove(profile);
                SaveProfiles();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
    }

    // --- Tipos de armazenamento ---

    private sealed class AccountStorage
    {
        public List<StoredProfile> Profiles { get; set; } = [];
    }

    private sealed class StoredProfile
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string? Uuid { get; set; }
        public string? SkinUrl { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
    }
}
