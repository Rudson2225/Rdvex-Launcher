using RedeNerd.Launcher.Core.Abstractions.Accounts;
using RedeNerd.Launcher.Core.Domain.Accounts;
using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Core.Application.Accounts;

/// <summary>
/// Criacao de perfil offline a partir do nome de jogador.
///
/// <para>
/// O id e o <c>--uuid</c> do vanilla prefixado, para que o launcher, o mundo e
/// qualquer ferramenta externa enxerguem o mesmo jogador. Nome invalido e erro
/// tipado — nao perfil silencioso com id vazio.
/// </para>
/// </summary>
public sealed class OfflineProfileFactory : IOfflineProfile
{
    private readonly TimeProvider _timeProvider;

    public OfflineProfileFactory(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    public bool IsValidPlayerName(string playerName) =>
        PlayerNameRules.IsValid(playerName);

    public AccountProfile Create(string playerName)
    {
        if (!PlayerNameRules.TryValidate(playerName, out var reason))
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                "Nome de jogador invalido: " + reason,
                new Dictionary<string, string> { ["field"] = "playerName" });
        }

        var uuid = OfflinePlayerId.Create(playerName);

        return new AccountProfile
        {
            Id = "offline-" + uuid,
            DisplayName = playerName,
            Kind = AccountKind.Offline,
            Uuid = uuid,
            CreatedAt = _timeProvider.GetUtcNow()
        };
    }
}