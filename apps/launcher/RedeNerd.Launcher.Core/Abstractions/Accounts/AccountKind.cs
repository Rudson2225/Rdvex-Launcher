namespace RedeNerd.Launcher.Core.Abstractions.Accounts;

public enum AccountKind
{
    /// <summary>
    /// Perfil local, identificado como offline na UI. Nao representa nenhuma
    /// autenticacao Microsoft e nunca deve ser apresentado como conta real.
    /// </summary>
    Offline = 0,

    Microsoft = 1,
}

/// <summary>
/// Perfil de jogador, sem nenhum segredo. Token de acesso, refresh token e
/// client secret vivem no adapter de autenticacao — nunca neste registro, nunca
/// em log, nunca na UI.
/// </summary>
public sealed record AccountProfile
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public required AccountKind Kind { get; init; }

    public string? Uuid { get; init; }

    public string? SkinUrl { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOffline => Kind == AccountKind.Offline;
}

/// <summary>
/// Perfis do launcher.
///
/// <para>
/// O launcher abre sem conta: nenhum fluxo obriga <c>SignIn</c> antes de
/// instanciar ou jogar. Offline e uma opcao valida e claramente identificada.
/// </para>
/// <para>
/// <b>Dependencia:</b> sem adapter registrado o Core falha com
/// <see cref="Domain.Errors.LauncherErrorCode.PlatformUnsupported"/> ao ser
/// consultado — nao devolve lista vazia fingindo que nao ha contas.
/// </para>
/// </summary>
public interface IAccountManager
{
    Task<IReadOnlyList<AccountProfile>> GetProfilesAsync(CancellationToken cancellationToken);

    Task<AccountProfile?> GetActiveProfileAsync(CancellationToken cancellationToken);

    Task<AccountProfile> CreateOfflineProfileAsync(string playerName, CancellationToken cancellationToken);

    /// <summary>Fluxo Microsoft via <see cref="IMicrosoftAuthProvider"/>. Nao obrigatorio para abrir o launcher.</summary>
    Task<AccountProfile> SignInMicrosoftAsync(CancellationToken cancellationToken);

    Task SelectAsync(string profileId, CancellationToken cancellationToken);

    Task SignOutAsync(string profileId, CancellationToken cancellationToken);
}

/// <summary>
/// Provedor OAuth da Microsoft.
///
/// <para>
/// Regras: fluxo publico com <b>PKCE</b>, client id configurado pelo host e
/// <b>sem client secret no Core</b> (secret em cliente distribuido e secret
/// vazado). O adapter e dono do armazenamento de token: este contrato devolve
/// apenas perfil, nunca credencial.
/// </para>
/// </summary>
public interface IMicrosoftAuthProvider
{
    Task<AccountProfile> AuthorizeAsync(CancellationToken cancellationToken);

    Task<bool> IsSessionValidAsync(string profileId, CancellationToken cancellationToken);
}

/// <summary>Criacao de perfil offline com validacao de nome de jogador.</summary>
public interface IOfflineProfile
{
    bool IsValidPlayerName(string playerName);

    AccountProfile Create(string playerName);
}
