using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Rdvex.Launcher.Desktop.Platform;

/// <summary>
/// Troca um classpath grande por um argument file do Java (<c>java @arquivo</c>).
/// No Windows o CreateProcess limita a linha de comando a 32767 caracteres, e o
/// classpath do Minecraft (centenas de jars) estoura esse limite antes de a JVM
/// nascer.
///
/// <para>
/// Formato do argument file (launcher do Java, JDK 9+): uma opção/argumento por
/// linha; <c>#</c> na primeira coluna comenta a linha; aspas agrupam texto com
/// espaço; a barra invertida escapa o caractere seguinte. Por isso os caminhos
/// são gravados com <c>/</c>, que o Java aceita no Windows.
/// </para>
/// </summary>
internal static class ArgFileWriter
{
    /// <summary>
    /// Folga para o resto da linha de comando (opções da JVM e argumentos do
    /// jogo) dentro dos 32767 caracteres do CreateProcess.
    /// </summary>
    internal const int DefaultClasspathLimit = 30_000;

    private const string CpOption = "-cp";
    private const string ClasspathOption = "-classpath";

    /// <summary>
    /// Devolve <paramref name="arguments"/> inalterados quando o classpath cabe
    /// na linha de comando. Acima de <paramref name="classpathLimit"/> grava o
    /// argument file e devolve a lista com o par <c>-cp &lt;classpath&gt;</c>
    /// trocado por <c>@arquivo</c>. <paramref name="argFilePath"/> é nulo quando
    /// nenhum arquivo foi criado.
    /// </summary>
    internal static IReadOnlyList<string> Apply(
        IReadOnlyList<string> arguments,
        out string? argFilePath,
        int classpathLimit = DefaultClasspathLimit)
    {
        argFilePath = null;

        for (var i = 0; i < arguments.Count - 1; i++)
        {
            var option = arguments[i];
            if (!string.Equals(option, CpOption, StringComparison.Ordinal) &&
                !string.Equals(option, ClasspathOption, StringComparison.Ordinal))
            {
                continue;
            }

            var classpath = arguments[i + 1];
            if (classpath.Length <= classpathLimit)
            {
                return arguments;
            }

            var path = Path.Combine(Path.GetTempPath(), $"rdvex-args-{Guid.NewGuid():N}.txt");

            try
            {
                File.WriteAllText(path, FormatFile(option, classpath), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // Escrita parcial não pode deixar lixo no %TEMP%; a falha original
                // sobe para o chamador decidir (o Start falha antes de existir JVM).
                Cleanup(path);
                throw;
            }

            argFilePath = path;

            var rewritten = new List<string>(arguments.Count);
            for (var j = 0; j < arguments.Count; j++)
            {
                if (j == i)
                {
                    rewritten.Add("@" + path);
                    j++; // pula o valor do classpath: o par inteiro virou @arquivo
                    continue;
                }

                rewritten.Add(arguments[j]);
            }

            return rewritten;
        }

        return arguments;
    }

    /// <summary>
    /// Apaga o argument file criado por <see cref="Apply"/>. Idempotente e nunca
    /// lança: a JVM pode ainda estar com o arquivo aberto quando a limpeza corre.
    /// </summary>
    internal static void Cleanup(string? argFilePath)
    {
        if (string.IsNullOrEmpty(argFilePath))
        {
            return;
        }

        try
        {
            File.Delete(argFilePath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string FormatFile(string option, string classpath)
    {
        // Barra invertida é escape no argfile: normalizar para '/' evita que
        // "C:\Users\..." vire "C:Users...". Aspas sempre: o separador ';' e
        // possíveis espaços ficam dentro do mesmo argumento.
        var normalized = classpath.Replace('\\', '/');

        var builder = new StringBuilder(normalized.Length + option.Length + 4);
        builder.Append(option).Append('\n');
        builder.Append('"').Append(normalized.Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"').Append('\n');
        return builder.ToString();
    }
}
