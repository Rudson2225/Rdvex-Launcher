namespace RedeNerd.Launcher.Core.Domain.Errors;

/// <summary>
/// Erros tipados do Core. O launcher fala "baixando", "verificando", "pronto";
/// quando algo quebra, a UI precisa de uma razao estavel para decidir se oferece
/// "tentar de novo", "escolher outro Java" ou "abrir o diagnostico". Uma string
/// livre nao serve para isso, e traduzir mensagem em log e fragil.
/// </summary>
public enum LauncherErrorCode
{
    /// <summary>Falha sem categoria conhecida. Deve ser rara: um codigo novo e melhor.</summary>
    Unknown = 0,

    /// <summary>Falha de rede (DNS, TLS, conexao recusada, 5xx apos retry).</summary>
    NetworkError = 1,

    /// <summary>Prazo estourado (conexao ou leitura).</summary>
    Timeout = 2,

    /// <summary>Sessao ausente, expirada ou rejeitada pelo backend.</summary>
    AuthenticationError = 3,

    /// <summary>Operacao recusada pelo sistema (permissao de arquivo, espaco em disco cheio como EACCES).</summary>
    PermissionDenied = 4,

    /// <summary>Manifest ilegivel, incompleto ou violando as regras de determinismo.</summary>
    ManifestInvalid = 5,

    /// <summary>Manifest esperado nao existe (instancia ou versao inexistente).</summary>
    ManifestNotFound = 6,

    /// <summary>Conteudo nao corresponde ao hash declarado.</summary>
    HashMismatch = 7,

    /// <summary>Arquivo que deveria existir nao esta no disco.</summary>
    FileMissing = 8,

    /// <summary>Falha de disco (ENOSPC, midia removida, IO em arquivo travado).</summary>
    DiskError = 9,

    /// <summary>Falha de leitura/escrita de arquivo sem categoria de disco especifica.</summary>
    IoError = 10,

    /// <summary>Nenhum runtime Java compativel foi encontrado.</summary>
    JavaNotFound = 11,

    /// <summary>Java existe, mas a versao/arquitetura nao atende a requisicao.</summary>
    JavaIncompatible = 12,

    /// <summary>Processo do jogo nao iniciou, morreu cedo ou retornou exit code inesperado.</summary>
    ProcessError = 13,

    /// <summary>Operacao cancelada pelo usuario ou pelo host. Nao e uma falha.</summary>
    Cancelled = 14,

    /// <summary>A plataforma atual nao suporta esta operacao (recurso sem adapter registrado).</summary>
    PlatformUnsupported = 15,

    /// <summary>Estado local inconsistente com a operacao pedida (ex.: instalar por cima sem sobrescrever).</summary>
    InvalidState = 16,

    /// <summary>Recurso pedido nao existe (instancia, perfil, catalogo).</summary>
    NotFound = 17,

    /// <summary>Entrada do usuario fora das regras (nome de jogador, valor vazio, formato errado).</summary>
    ValidationError = 18,
}

public static class LauncherErrorCodes
{
    /// <summary>
    /// Se vale a pena tentar de novo sem intervencao do usuario. Hash mismatch
    /// tambem e retentavel: o proximo download pode vir integro.
    /// </summary>
    public static bool IsRetryable(LauncherErrorCode code) => code switch
    {
        LauncherErrorCode.NetworkError => true,
        LauncherErrorCode.Timeout => true,
        LauncherErrorCode.HashMismatch => true,
        LauncherErrorCode.DiskError => true,
        LauncherErrorCode.IoError => true,
        LauncherErrorCode.ProcessError => true,
        LauncherErrorCode.Unknown => true,
        _ => false,
    };

    /// <summary>
    /// Linguagem simples e em portugues para a UI (ARCHITECTURE.md §49: detalhe
    /// tecnico fica no diagnostico, nunca na cara do jogador).
    /// </summary>
    public static string ToUserMessage(LauncherErrorCode code) => code switch
    {
        LauncherErrorCode.NetworkError => "Falha de conexao. Verifique sua internet e tente de novo.",
        LauncherErrorCode.Timeout => "A operacao demorou mais do que o esperado. Tente de novo.",
        LauncherErrorCode.AuthenticationError => "Sua sessao nao e valida. Entre novamente.",
        LauncherErrorCode.PermissionDenied => "O launcher nao tem permissao para escrever nesse local.",
        LauncherErrorCode.ManifestInvalid => "O pacote desta instancia esta invalido. Tente reparar a instancia.",
        LauncherErrorCode.ManifestNotFound => "Nao foi encontrado nenhum pacote para esta instancia.",
        LauncherErrorCode.HashMismatch => "Um arquivo baixado nao bate com o esperado. Ele sera baixado de novo.",
        LauncherErrorCode.FileMissing => "Faltam arquivos nesta instancia. Tente reparar.",
        LauncherErrorCode.DiskError => "Falha de disco. Verifique o espaco livre e tente de novo.",
        LauncherErrorCode.IoError => "Falha ao ler ou gravar arquivos. Tente de novo.",
        LauncherErrorCode.JavaNotFound => "Nenhum Java compativel foi encontrado para esta versao do Minecraft.",
        LauncherErrorCode.JavaIncompatible => "O Java encontrado nao e compativel com esta versao do Minecraft.",
        LauncherErrorCode.ProcessError => "O Minecraft encerrou de forma inesperada.",
        LauncherErrorCode.Cancelled => "Operacao cancelada.",
        LauncherErrorCode.PlatformUnsupported => "Esta plataforma ainda nao suporta esta funcao.",
        LauncherErrorCode.InvalidState => "A instancia esta em um estado que nao permite esta operacao.",
        LauncherErrorCode.NotFound => "O recurso pedido nao foi encontrado.",
        LauncherErrorCode.ValidationError => "Algum valor informado nao e valido. Confira o que foi digitado.",
        _ => "Algo deu errado. Consulte os diagnosticos do launcher.",
    };
}
