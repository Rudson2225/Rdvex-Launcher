using System.Security.Cryptography;
using System.Text;

namespace RedeNerd.Launcher.Core.Domain.Accounts;

/// <summary>
/// Identidade deterministica de perfil offline.
///
/// <para>
/// O <c>--uuid</c> de um perfil offline e o mesmo que
/// <c>UUID.nameUUIDFromBytes("OfflinePlayer:" + nome)</c> calcula no vanilla:
/// MD5 com versao 3 e variante IETF. Bater com esse algoritmo nao e capricho de
/// compatibilidade — e o que faz o mundo, os servidores em modo offline e
/// qualquer ferramenta externa enxergarem o mesmo jogador.
/// </para>
/// <para>
/// O MD5 aqui e especificacao, nao segredo: ele identifica um nome, nao protege
/// nada. Nenhum caminho de seguranca do launcher depende deste valor.
/// </para>
/// </summary>
public static class OfflinePlayerId
{
    private const string Prefix = "OfflinePlayer:";

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA5351:Do not use a broken cryptographic algorithm",
        Justification = "MD5 e o algoritmo que a especificacao do UUID offline do vanilla exige. Ele identifica um nome; nenhuma decisao de seguranca depende dele.")]
    public static string Create(string playerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerName);

        var hash = MD5.HashData(Encoding.UTF8.GetBytes(Prefix + playerName));

        // RFC 4122: versao 3 (MD5) nos 4 bits altos do byte 6, variante IETF
        // nos 2 bits altos do byte 8 — sem isso, o UUID nao e interoperavel.
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

        // Porque nao `new Guid(byte[])`: aquele construtor trata os primeiros 4
        // bytes como little-endian e troca o formato do vanilla. O hex puro e
        // a ordem que UUID.texto() devolve.
        var hex = Convert.ToHexStringLower(hash);
        return string.Create(
            36,
            hex,
            static (destination, source) =>
            {
                source.AsSpan(0, 8).CopyTo(destination);
                destination[8] = '-';
                source.AsSpan(8, 4).CopyTo(destination[9..]);
                destination[13] = '-';
                source.AsSpan(12, 4).CopyTo(destination[14..]);
                destination[18] = '-';
                source.AsSpan(16, 4).CopyTo(destination[19..]);
                destination[23] = '-';
                source.AsSpan(20, 12).CopyTo(destination[24..]);
            });
    }
}
