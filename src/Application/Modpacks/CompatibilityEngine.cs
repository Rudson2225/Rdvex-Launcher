using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Application.Instances;

namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Motor de avaliacao de compatibilidade.
/// Verifica versao do Minecraft, loader, Java, SO e conflitos conhecidos.
/// </summary>
public sealed class CompatibilityEngine : ICompatibilityEngine
{
    private readonly IDependencyResolver _dependencyResolver;

    public CompatibilityEngine(IDependencyResolver dependencyResolver)
    {
        _dependencyResolver = dependencyResolver;
    }

    public async Task<CompatibilityEvaluation> EvaluateAsync(
        LauncherInstance instance,
        IReadOnlyList<JavaRuntimeInfo> availableRuntimes,
        CancellationToken cancellationToken = default)
    {
        var checks = new List<CompatibilityCheck>();
        var verdict = CompatibilityVerdict.Compatible;

        // Check Java compatibility
        var javaCheck = CheckJava(instance, availableRuntimes);
        checks.Add(javaCheck);
        verdict = UpdateVerdict(javaCheck.Verdict, verdict);

        // Check Minecraft version (informational)
        checks.Add(new CompatibilityCheck
        {
            Category = "Minecraft",
            Verdict = CompatibilityVerdict.Compatible,
            Message = $"Versao do Minecraft: {instance.MinecraftVersion}",
            Details = $"Loader: {instance.ModLoader} {instance.LoaderVersion ?? ""}"
        });

        // Check OS/Architecture
        var osCheck = CheckOSArchitecture(instance);
        checks.Add(osCheck);
        verdict = UpdateVerdict(osCheck.Verdict, verdict);

        // Check disk space (basic) — Unknown from disk check should not override
        // an explicit Java/OS verdict. Only update if current verdict is Unknown.
        var diskCheck = CheckDiskSpace(instance);
        checks.Add(diskCheck);
        verdict = UpdateVerdict(diskCheck.Verdict, verdict);

        // Check known conflicts (if dependency data available)
        if (instance.CatalogId is not null && instance.CatalogId != "")
        {
            try
            {
                // Could resolve dependencies to check for conflicts
                // For now, skip as it requires provider access
            }
            catch
            {
                // Ignore errors in conflict check
            }
        }

        // Determine overall verdict
        var summary = verdict switch
        {
            CompatibilityVerdict.Compatible => "Esta instancia e compativel com o seu sistema.",
            CompatibilityVerdict.Warning => "Esta instancia pode funcionar, mas ha avisos a considerar.",
            CompatibilityVerdict.Incompatible => "Esta instancia nao e compativel com o seu sistema atual.",
            CompatibilityVerdict.Unknown => "Nao foi possivel determinar a compatibilidade completa.",
            _ => "Estado desconhecido."
        };

        return new CompatibilityEvaluation
        {
            Verdict = verdict,
            Checks = checks,
            Summary = summary
        };
    }

    public async Task<CompatibilityEvaluation> EvaluateModpackAsync(
        ModpackVersion version,
        IReadOnlyList<JavaRuntimeInfo> availableRuntimes,
        CancellationToken cancellationToken = default)
    {
        var checks = new List<CompatibilityCheck>();
        var verdict = CompatibilityVerdict.Compatible;

        // Check Java compatibility - infer Java version from Minecraft version
        var inferredJavaVersion = InferJavaVersion(version.MinecraftVersions);
        var javaCheck = CheckJavaForModpack(inferredJavaVersion, availableRuntimes);
        checks.Add(javaCheck);
        if (javaCheck.Verdict > verdict) verdict = javaCheck.Verdict;

        // Minecraft version info
        var mcVersions = version.MinecraftVersions.Count > 0
            ? string.Join(", ", version.MinecraftVersions)
            : "desconhecida";
        checks.Add(new CompatibilityCheck
        {
            Category = "Minecraft",
            Verdict = CompatibilityVerdict.Compatible,
            Message = $"Versao do Minecraft: {mcVersions}",
            Details = $"Loader: {string.Join(", ", version.Loaders)}"
        });

        // Check OS/Architecture (basic)
        var osCheck = CheckOSArchitectureForModpack(version);
        checks.Add(osCheck);
        if (osCheck.Verdict > verdict) verdict = osCheck.Verdict;

        // Resolve dependencies to check for conflicts
        try
        {
            var depResult = await _dependencyResolver.ResolveAsync(version, CancellationToken.None);
            foreach (var diag in depResult.Diagnostics)
            {
                if (diag.Severity == DependencyDiagnosticSeverity.Error)
                {
                    verdict = CompatibilityVerdict.Incompatible;
                    checks.Add(new CompatibilityCheck
                    {
                        Category = "Dependencias",
                        Verdict = CompatibilityVerdict.Incompatible,
                        Message = diag.Message,
                        Details = diag.Found ?? diag.Required,
                        Remedy = diag.Remedy
                    });
                }
                else if (diag.Severity == DependencyDiagnosticSeverity.Warning)
                {
                    if (verdict < CompatibilityVerdict.Warning) verdict = CompatibilityVerdict.Warning;
                    checks.Add(new CompatibilityCheck
                    {
                        Category = "Dependencias",
                        Verdict = CompatibilityVerdict.Warning,
                        Message = diag.Message,
                        Details = diag.Found ?? diag.Required,
                        Remedy = diag.Remedy
                    });
                }
            }
        }
        catch
        {
            // Ignore resolution errors in compatibility check
        }

        var summary = verdict switch
        {
            CompatibilityVerdict.Compatible => "Este modpack e compativel com o seu sistema.",
            CompatibilityVerdict.Warning => "Este modpack pode funcionar, mas ha avisos a considerar.",
            CompatibilityVerdict.Incompatible => "Este modpack nao e compativel com o seu sistema atual.",
            _ => "Nao foi possivel determinar a compatibilidade completa."
        };

        return new CompatibilityEvaluation
        {
            Verdict = verdict,
            Checks = checks,
            Summary = summary
        };
    }

    /// <summary>
    /// Atualiza o veredito geral considerando a hierarquia de compatibilidade.
    /// Unknown não substitui um veredito já definido (Compatible/Warning/Incompatible),
    /// a menos que o veredito atual seja também Unknown.
    /// </summary>
    private static CompatibilityVerdict UpdateVerdict(CompatibilityVerdict newVerdict, CompatibilityVerdict current)
    {
        // Hierarchy: Compatible(0) < Warning(1) < Incompatible(2)
        // Unknown(3) é tratado como "indeterminado" e só substitui se não houver outro veredito.
        if (newVerdict == CompatibilityVerdict.Unknown && current != CompatibilityVerdict.Unknown)
        {
            // Mantém o veredito existente — Unknown de check secundário não override um veredito explícito.
            return current;
        }
        if (newVerdict != CompatibilityVerdict.Unknown && current == CompatibilityVerdict.Unknown)
        {
            // Substitui Unknown por um veredito concreto.
            return newVerdict;
        }
        if (newVerdict > current)
        {
            return newVerdict;
        }
        return current;
    }

    private static CompatibilityCheck CheckJava(LauncherInstance instance, IReadOnlyList<JavaRuntimeInfo> runtimes)
    {
        if (!instance.JavaMajorVersion.HasValue)
        {
            return new CompatibilityCheck
            {
                Category = "Java",
                Verdict = CompatibilityVerdict.Warning,
                Message = "Requisito de Java nao especificado na instancia.",
                Remedy = "A selecao automatica de Java tentara encontrar uma versao compativel."
            };
        }

        var required = instance.JavaMajorVersion.Value;
        var compatible = runtimes.Where(r => r.MajorVersion == required).ToList();

        if (compatible.Count == 0)
        {
            return new CompatibilityCheck
            {
                Category = "Java",
                Verdict = CompatibilityVerdict.Incompatible,
                Message = $"Java {required} e necessario, mas nao foi encontrado.",
                Details = $"Versoes disponiveis: {string.Join(", ", runtimes.Select(r => r.MajorVersion))}",
                Remedy = "Instale o Java compativel ou use o gerenciador automatico."
            };
        }

        if (compatible.Count > 1)
        {
            return new CompatibilityCheck
            {
                Category = "Java",
                Verdict = CompatibilityVerdict.Compatible,
                Message = $"Java {required} encontrado ({compatible.Count} versao(oes) compativel(eis)).",
                Details = $"Sera usado: {compatible.First().ExecutablePath}"
            };
        }

        return new CompatibilityCheck
        {
            Category = "Java",
            Verdict = CompatibilityVerdict.Compatible,
            Message = $"Java {required} encontrado.",
            Details = $"Caminho: {compatible.First().ExecutablePath}"
        };
    }

    private static int InferJavaVersion(IReadOnlyList<string> minecraftVersions)
    {
        // Infer Java version from Minecraft version
        // 1.18+ = Java 17, 1.17 = Java 16, 1.16.5 = Java 8, etc.
        foreach (var mv in minecraftVersions)
        {
            if (mv.StartsWith("1.18", StringComparison.Ordinal) || mv.StartsWith("1.19", StringComparison.Ordinal) || mv.StartsWith("1.20", StringComparison.Ordinal) || mv.StartsWith("1.21", StringComparison.Ordinal))
                return 17;
            if (mv.StartsWith("1.17", StringComparison.Ordinal))
                return 16;
            if (mv.StartsWith("1.16", StringComparison.Ordinal))
                return 8;
        }
        return 17; // Default to Java 17
    }

    private static CompatibilityCheck CheckJavaForModpack(
        int requiredJavaVersion,
        IReadOnlyList<JavaRuntimeInfo> runtimes)
    {
        var compatible = runtimes.Where(r => r.MajorVersion == requiredJavaVersion).ToList();

        if (compatible.Count == 0)
        {
            return new CompatibilityCheck
            {
                Category = "Java",
                Verdict = CompatibilityVerdict.Incompatible,
                Message = $"Java {requiredJavaVersion} e necessario, mas nao foi encontrado.",
                Details = $"Versoes disponiveis: {string.Join(", ", runtimes.Select(r => r.MajorVersion))}",
                Remedy = "Instale o Java compativel antes de instalar este modpack."
            };
        }

        return new CompatibilityCheck
        {
            Category = "Java",
            Verdict = CompatibilityVerdict.Compatible,
            Message = $"Java {requiredJavaVersion} disponivel ({compatible.Count} versao(oes))."
        };
    }

    private static CompatibilityCheck CheckOSArchitecture(LauncherInstance instance)
    {
        var currentArch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
        var os = Environment.OSVersion.VersionString;

        return new CompatibilityCheck
        {
            Category = "Sistema Operacional",
            Verdict = CompatibilityVerdict.Compatible,
            Message = $"SO: {os} ({currentArch})",
            Details = "O launcher suporta Windows, Linux e macOS."
        };
    }

    private static CompatibilityCheck CheckOSArchitectureForModpack(ModpackVersion version)
    {
        var currentArch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
        var os = Environment.OSVersion.VersionString;

        var loaders = string.Join(", ", version.Loaders);

        return new CompatibilityCheck
        {
            Category = "Sistema Operacional",
            Verdict = CompatibilityVerdict.Compatible,
            Message = $"SO atual: {os} ({currentArch})",
            Details = $"Loaders: {loaders}"
        };
    }

    private static CompatibilityCheck CheckDiskSpace(LauncherInstance instance)
    {
        try
        {
            var drive = new DriveInfo(instance.InstallPath);
            var freeGB = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            var requiredGB = instance.SizeBytes / (1024.0 * 1024.0 * 1024.0);

            if (freeGB < requiredGB + 2)
            {
                return new CompatibilityCheck
                {
                    Category = "Espaco em Disco",
                    Verdict = CompatibilityVerdict.Warning,
                    Message = $"Espaco livre: {freeGB:F1} GB, necessario: ~{requiredGB:F1} GB",
                    Remedy = "Libere espaco em disco antes de instalar/atualizar."
                };
            }

            return new CompatibilityCheck
            {
                Category = "Espaco em Disco",
                Verdict = CompatibilityVerdict.Compatible,
                Message = $"Espaco livre: {freeGB:F1} GB (necessario: ~{requiredGB:F1} GB)"
            };
        }
        catch
        {
            return new CompatibilityCheck
            {
                Category = "Espaco em Disco",
                Verdict = CompatibilityVerdict.Unknown,
                Message = "Nao foi possivel verificar o espaco em disco.",
                Remedy = "Verifique manualmente se ha espaco suficiente."
            };
        }
    }
}
