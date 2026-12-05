using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rdvex.Application.DownloadEngine;
using Rdvex.Application.Instances;
using Rdvex.Application.Modpacks;
using Rdvex.Domain.Instances;
using Rdvex.Domain.Modpacks;
using Rdvex.Infrastructure.DownloadEngine;
using Rdvex.Infrastructure.InstanceManagerImpl;
using Rdvex.Infrastructure.Security;
using Xunit;
using Xunit.Sdk;
using InfrastructureLaunchService = Rdvex.Infrastructure.InstanceManagerImpl.LaunchService;

namespace Rdvex.IntegrationTests;

/// <summary>
/// Sessao 2 / tarefa 1: E2E com JVM real.
///
/// Fluxo provado, sem internet:
/// 1. Um servidor HTTP de loopback serve um perfil Fabric falso e 3 artefatos
///    (fabric-loader, intermediary e sponge-mixin) + 2 mods.
/// 2. <see cref="ModLoaderCatalogue"/> le o JSON do Fabric (main class e
///    classpath) e <see cref="ModLoaderInstaller"/> baixa/verifica os arquivos
///    pelo motor de download de producao e grava <c>.minecraft/loader.json</c>.
/// 3. <see cref="InfrastructureLaunchService"/> resolve o main class do perfil,
///    monta <c>-Xms</c>, <c>-Xmx</c>, <c>-cp</c>, main class e <c>--version</c>.
/// 4. Um processo Java real e iniciado. O main class de teste (compilado com o
///    javac da maquina) imprime "Setting user:" e "LWJGL Version:" e cria um
///    shell + sleep filhos, para provar o kill da arvore.
/// 5. O kill e feito com <c>entireProcessTree: true</c> e os PIDs pai/filhos
///    sao conferidos mortos.
///
/// REAL: HTTP local, catalogo Fabric, download engine, hashing, instalador,
/// arquivos em disco, processo Java, stdout, PIDs e kill de arvore.
/// DE TESTE: o <see cref="IProcessExecutor"/> que redireciona stdout (o
/// <see cref="SystemProcessExecutor"/> de producao herda os handles e nao expoe
/// stdout — ver relatorio). O segundo teste usa o executor de producao para
/// provar o kill da arvore sem depender do adaptador de stdout.
///
/// Java 25 e aceito: o main class sintetico e compilado pelo javac local. O
/// perfil declara Java 21 (minimo do Fabric para 1.20.1); se a maquina nao
/// tiver JDK 21+, o teste e marcado como skip por <see cref="RequiresJavaFactAttribute"/>.
/// </summary>
[Trait("Category", "Jvm")]
public sealed class LauncherJvmEndToEndTests
{
    /// <summary>
    /// Cenario completo: download local -> perfil Fabric -> JVM real -> stdout
    /// do jogo -> kill da arvore pelo <see cref="InfrastructureLaunchService"/>.
    /// </summary>
    [RequiresJavaFact(21, Timeout = 120_000)]
    public async Task Fabric_profile_downloads_launches_real_jvm_and_kills_the_tree()
    {
        using var testCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        testCts.CancelAfter(TimeSpan.FromMinutes(2));
        var ct = testCts.Token;

        JvmE2EEnvironment? environment = null;
        RedirectingProcessExecutor? executor = null;
        var childPids = new List<int>();

        try
        {
            environment = await PrepareAsync(ct);
            executor = new RedirectingProcessExecutor();

            var launchService = new InfrastructureLaunchService(
                executor,
                new RealJavaResolver(environment.JavaPath, environment.JavaMajor),
                new PhysicalFileSystem(),
                NullLogger<InfrastructureLaunchService>.Instance);

            var launch = await launchService.LaunchAsync(
                new InstanceLaunchContext
                {
                    InstanceId = "jvm-e2e",
                    JavaExecutablePath = environment.JavaPath,
                    InstanceDirectory = environment.InstanceDir,
                    WorkingDirectory = environment.InstanceDir,
                    MinimumMemoryMB = 512,
                    MaximumMemoryMB = 1024,
                    ExtraJvmArguments = [$"-Drdvex.childPidFile={environment.ChildPidFile}"],
                    ExtraGameArguments = ["--version", "1.20.1", "--username", "RdvexE2E"],
                    EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["RDVEX_E2E"] = "jvm-real",
                    },
                },
                ct);

            Assert.True(launch.Success, launch.ErrorMessage);
            Assert.NotNull(launch.ProcessId);
            Assert.True(launch.ProcessId > 0);

            var handle = Assert.IsType<RedirectingProcessHandle>(executor.LastHandle);
            var arguments = executor.LastArguments.ToList();

            // 3. JVM args completos: memoria, classpath, main class e --version.
            Assert.Contains("-Xms512M", arguments);
            Assert.Contains("-Xmx1024M", arguments);
            var classpathIndex = arguments.IndexOf("-cp");
            Assert.True(classpathIndex >= 0, "o comando do jogo deve conter -cp");
            var classpath = arguments[classpathIndex + 1];
            Assert.Contains(
                Path.Combine(environment.InstanceDir, environment.LoaderJarPath.Replace('/', Path.DirectorySeparatorChar)),
                classpath,
                StringComparison.Ordinal);
            Assert.Contains(
                Path.Combine(environment.InstanceDir, environment.IntermediaryJarPath.Replace('/', Path.DirectorySeparatorChar)),
                classpath,
                StringComparison.Ordinal);
            Assert.Contains(
                Path.Combine(environment.InstanceDir, environment.MixinJarPath.Replace('/', Path.DirectorySeparatorChar)),
                classpath,
                StringComparison.Ordinal);
            Assert.Equal("net.fabricmc.devlaunchinjector.Main", arguments[classpathIndex + 2]);
            Assert.Contains("--version", arguments);
            Assert.Contains("1.20.1", arguments);
            Assert.Equal(environment.InstanceDir, executor.LastWorkingDirectory);
            Assert.Equal("jvm-real", executor.LastEnvironment["RDVEX_E2E"]);
            Console.WriteLine($"[JVM-E2E] args={string.Join(" ", arguments)}");

            // 4. Stdout do processo Java real, com timeout.
            var stdout = await ReadUntilAsync(
                handle.StandardOutput,
                received => received.Any(static line => line.Contains("Setting user: RdvexE2E", StringComparison.Ordinal))
                         && received.Any(static line => line.Contains("LWJGL Version:", StringComparison.Ordinal))
                         && received.Any(static line => line.Contains("java.version:", StringComparison.Ordinal))
                         && received.Any(static line => line.Contains("RDVEX_E2E: jvm-real", StringComparison.Ordinal))
                         && received.Any(static line => line.Contains("arg: --version", StringComparison.Ordinal))
                         && received.Any(static line => line.Contains("arg: 1.20.1", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(20),
                ct);

            Assert.Contains(stdout, static line => line.Contains("Setting user: RdvexE2E", StringComparison.Ordinal));
            Assert.Contains(stdout, static line => line.Contains("LWJGL Version:", StringComparison.Ordinal));
            Assert.Contains(stdout, line => line.Contains($"java.version: {environment.JavaMajor}", StringComparison.Ordinal));
            Assert.Contains(stdout, static line => line.Contains("arg: --version", StringComparison.Ordinal));
            Assert.Contains(stdout, static line => line.Contains("arg: 1.20.1", StringComparison.Ordinal));
            Assert.Contains(stdout, static line => line.Contains("RDVEX_E2E: jvm-real", StringComparison.Ordinal));
            Console.WriteLine($"[JVM-E2E] stdout={string.Join(" | ", stdout)}");

            // 5. O main class criou um shell + sleep; ambos precisam morrer no kill.
            childPids.AddRange(await WaitForPidsAsync(environment.ChildPidFile, TimeSpan.FromSeconds(10), ct));
            Assert.Equal(2, childPids.Count);
            Assert.All(childPids, pid => Assert.True(IsAlive(pid), $"PID filho {pid} deveria estar vivo antes do kill."));

            var stopped = await launchService.StopAsync("jvm-e2e", ct);
            Assert.True(stopped);
            Assert.True(handle.KilledEntireTree, "KillAsync deve usar Process.Kill(entireProcessTree: true).");
            Assert.False(IsAlive(checked((int)launch.ProcessId!.Value)), "o processo Java deve estar morto.");
            await WaitUntilAsync(() => childPids.All(static pid => !IsAlive(pid)), TimeSpan.FromSeconds(10), ct);
            Assert.Equal(InstanceStatus.Ready, await launchService.GetStatusAsync("jvm-e2e", ct));
            Console.WriteLine(
                $"[JVM-E2E] pid={launch.ProcessId} childPids={string.Join(",", childPids)} " +
                $"killedTree={handle.KilledEntireTree} status=Ready");
        }
        finally
        {
            if (executor?.LastHandle is { } handle)
            {
                using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await handle.KillAsync(cleanupCts.Token);
                }
                catch (Exception)
                {
                    // cleanup nunca deve mascarar a falha original
                }

                handle.Dispose();
            }

            executor?.Dispose();
            foreach (var pid in childPids)
            {
                KillPid(pid);
            }

            environment?.Dispose();
        }
    }

    /// <summary>
    /// Prova o kill da arvore no caminho de producao: <see cref="SystemProcessExecutor"/>
    /// inicia a JVM real e <see cref="InfrastructureLaunchService.StopAsync"/>
    /// chama <c>Kill(entireProcessTree: true)</c>. O stdout e herdado (nao
    /// redirecionado), por isso a evidencia vem do arquivo de PIDs escrito pelo
    /// main class, nao de um adaptador de stdout.
    /// </summary>
    [RequiresJavaFact(21, Timeout = 120_000)]
    public async Task Production_process_executor_kills_the_entire_jvm_tree()
    {
        using var testCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        testCts.CancelAfter(TimeSpan.FromMinutes(2));
        var ct = testCts.Token;

        JvmE2EEnvironment? environment = null;
        var childPids = new List<int>();
        long? launchedPid = null;

        try
        {
            environment = await PrepareAsync(ct);

            var launchService = new InfrastructureLaunchService(
                new SystemProcessExecutor(),
                new RealJavaResolver(environment.JavaPath, environment.JavaMajor),
                new PhysicalFileSystem(),
                NullLogger<InfrastructureLaunchService>.Instance);

            var launch = await launchService.LaunchAsync(
                new InstanceLaunchContext
                {
                    InstanceId = "jvm-e2e-kill",
                    JavaExecutablePath = environment.JavaPath,
                    InstanceDirectory = environment.InstanceDir,
                    WorkingDirectory = environment.InstanceDir,
                    MinimumMemoryMB = 512,
                    MaximumMemoryMB = 1024,
                    ExtraJvmArguments = [$"-Drdvex.childPidFile={environment.ChildPidFile}"],
                    ExtraGameArguments = ["--version", "1.20.1"],
                },
                ct);

            Assert.True(launch.Success, launch.ErrorMessage);
            launchedPid = launch.ProcessId;
            Assert.NotNull(launchedPid);
            Assert.True(launchedPid > 0);

            childPids.AddRange(await WaitForPidsAsync(environment.ChildPidFile, TimeSpan.FromSeconds(20), ct));
            Assert.Equal(2, childPids.Count);
            Assert.All(childPids, pid => Assert.True(IsAlive(pid), $"PID filho {pid} deveria estar vivo antes do kill."));

            var stopped = await launchService.StopAsync("jvm-e2e-kill", ct);
            Assert.True(stopped);
            Assert.False(IsAlive(checked((int)launchedPid.Value)), "o processo Java deve estar morto.");
            await WaitUntilAsync(() => childPids.All(static pid => !IsAlive(pid)), TimeSpan.FromSeconds(10), ct);
            Assert.Equal(InstanceStatus.Ready, await launchService.GetStatusAsync("jvm-e2e-kill", ct));
        }
        finally
        {
            if (launchedPid is { } pid)
            {
                KillPid(checked((int)pid));
            }

            foreach (var childPid in childPids)
            {
                KillPid(childPid);
            }

            environment?.Dispose();
        }
    }

    /// <summary>
    /// Monta o "modpack minimo" inteiro em um diretorio temporario isolado:
    /// compila o main class Java, cria 3 jars do loader, sobe o servidor local,
    /// resolve o perfil Fabric, baixa/verifica os 3 artefatos e 2 mods.
    /// </summary>
    private static async Task<JvmE2EEnvironment> PrepareAsync(CancellationToken ct)
    {
        var javaPath = JavaProbe.FindOnPath("java");
        var javacPath = JavaProbe.FindOnPath("javac");
        if (javaPath is null || javacPath is null)
        {
            Assert.Skip("java/javac nao encontrados no PATH; o E2E com JVM real exige um JDK 21+.");
            return null!;
        }

        var javaMajor = JavaProbe.GetMajor(javaPath);
        if (javaMajor < 21)
        {
            Assert.Skip($"Java 21+ e necessario para o perfil Fabric 1.20.1; encontrado Java {javaMajor} em {javaPath}.");
            return null!;
        }

        var javacMajor = JavaProbe.GetJavacMajor(javacPath);
        if (javacMajor < 21)
        {
            Assert.Skip($"javac 21+ e necessario para compilar o main class de teste; encontrado javac {javacMajor} em {javacPath}.");
            return null!;
        }

        var root = Path.Combine(Path.GetTempPath(), "rdvex-jvm-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var instanceDir = Path.Combine(root, "instances", "jvm-e2e");
        Directory.CreateDirectory(instanceDir);

        var origin = new LocalArtifactServer();
        var httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        DownloadManager? manager = null;

        try
        {
            var artifacts = await BuildJarsAsync(root, javacPath, ct);

            const string loaderRelative = "net/fabricmc/fabric-loader/0.15.11/fabric-loader-0.15.11.jar";
            const string intermediaryRelative = "net/fabricmc/intermediary/1.20.1/intermediary-1.20.1.jar";
            const string mixinRelative = "net/fabricmc/sponge-mixin/0.12.5/sponge-mixin-0.12.5.jar";
            const string loaderPath = "libraries/" + loaderRelative;
            const string intermediaryPath = "libraries/" + intermediaryRelative;
            const string mixinPath = "libraries/" + mixinRelative;

            // MavenFile monta a URL como {repo}/{groupPath}/{artifact}/{version}/...,
            // sem o prefixo "libraries/" que so existe no caminho do manifest.
            origin.Add("/maven/" + loaderRelative, artifacts.Loader);
            origin.Add("/maven/" + intermediaryRelative, artifacts.Intermediary);
            origin.Add("/maven/" + mixinRelative, artifacts.Mixin);
            origin.Add("/v2/versions/loader/1.20.1", Encoding.UTF8.GetBytes(BuildFabricMeta(origin, artifacts)));

            // 2. Resolve o loader pelo JSON do Fabric, sem internet.
            var catalogue = new ModLoaderCatalogue(
                httpClient,
                Options.Create(new ModLoaderCatalogueOptions { FabricMetaUrl = origin.BaseUrl }),
                NullLogger<ModLoaderCatalogue>.Instance);

            var release = await catalogue.GetRecommendedAsync("fabric", "1.20.1", ct);
            Assert.NotNull(release);
            Assert.Equal("fabric", release.LoaderId);
            Assert.Equal("0.15.11", release.LoaderVersion);
            Assert.Equal(21, release.MinimumJavaMajor);
            Assert.Equal("net.fabricmc.devlaunchinjector.Main", release.MainClass);
            Assert.Equal(3, release.Files.Count);
            Assert.Equal([loaderPath, intermediaryPath, mixinPath], release.ClasspathLibraries);

            // 2b. Download/verificacao pelo motor de producao + perfil em disco.
            manager = CreateDownloadManager(root, httpClient);
            var installer = new ModLoaderInstaller(
                manager,
                new PhysicalFileSystem(),
                new HashingService(),
                NullLogger<ModLoaderInstaller>.Instance);

            var installation = await installer.InstallAsync(
                "jvm-e2e",
                release,
                instanceDir,
                progress: null,
                ct);

            Assert.Equal(3, installation.InstalledPaths.Count);
            foreach (var path in installation.InstalledPaths)
            {
                var diskPath = Path.Combine(instanceDir, path.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(diskPath), $"artefato nao baixado: {diskPath}");

                var mavenRelative = path.StartsWith("libraries/", StringComparison.Ordinal)
                    ? path["libraries/".Length..]
                    : path;
                Assert.True(
                    origin.RequestsFor("/maven/" + mavenRelative) >= 1,
                    $"o download de {path} nao passou pelo servidor local");
            }

            var profilePath = Path.Combine(instanceDir, ".minecraft", "loader.json");
            Assert.True(File.Exists(profilePath), "ModLoaderInstaller deve gravar .minecraft/loader.json");
            using var profile = JsonDocument.Parse(await File.ReadAllTextAsync(profilePath, ct));
            Assert.Equal(
                "net.fabricmc.devlaunchinjector.Main",
                profile.RootElement.GetProperty("mainClass").GetString());
            Assert.Equal(21, profile.RootElement.GetProperty("minimumJavaMajor").GetInt32());
            Assert.Equal(3, profile.RootElement.GetProperty("libraries").GetArrayLength());

            // 1b. Dois mods do "modpack minimo", tambem via HTTP local + hash real.
            var modA = Encoding.UTF8.GetBytes("Rdvex JVM E2E - mod A");
            var modB = Encoding.UTF8.GetBytes("Rdvex JVM E2E - mod B");
            origin.Add("/mods/rdvex-test-mod-a.jar", modA);
            origin.Add("/mods/rdvex-test-mod-b.jar", modB);

            var modPlan = new DownloadPlan
            {
                ProjectId = ModpackId.Create(ModpackSource.Network, "rdvex-jvm-e2e", "network"),
                VersionId = "1.0.0",
                Items =
                [
                    ModItem("mods/rdvex-test-mod-a.jar", origin, modA),
                    ModItem("mods/rdvex-test-mod-b.jar", origin, modB),
                ],
            };

            var modsDownloaded = await manager.DownloadAsync(modPlan, instanceDir, progress: null, ct);
            Assert.True(modsDownloaded, "o download dos 2 mods falhou");
            Assert.True(File.Exists(Path.Combine(instanceDir, "mods", "rdvex-test-mod-a.jar")));
            Assert.True(File.Exists(Path.Combine(instanceDir, "mods", "rdvex-test-mod-b.jar")));

            return new JvmE2EEnvironment
            {
                Root = root,
                InstanceDir = instanceDir,
                JavaPath = javaPath,
                JavaMajor = javaMajor,
                Origin = origin,
                HttpClient = httpClient,
                Manager = manager,
                Release = release,
                ChildPidFile = CreateChildPidFile(instanceDir),
                LoaderJarPath = loaderPath,
                IntermediaryJarPath = intermediaryPath,
                MixinJarPath = mixinPath,
            };
        }
        catch
        {
            manager?.Dispose();
            httpClient.Dispose();
            origin.Dispose();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // diretorio temporario; nao mascara a falha original
            }

            throw;
        }
    }

    private static DownloadItem ModItem(string path, LocalArtifactServer origin, byte[] bytes) => new()
    {
        Path = path,
        Url = origin.UrlFor("/" + path),
        Size = bytes.Length,
        Hashes =
        [
            FileHash.Create(
                HashAlgorithmKind.Sha512,
                Convert.ToHexStringLower(SHA512.HashData(bytes)),
                isAuthoritative: true),
        ],
    };

    /// <summary>
    /// JSON no formato real do meta do Fabric (GET /v2/versions/loader/{mc}),
    /// com 3 libraries "common" e min_java_version 21.
    /// </summary>
    private static string BuildFabricMeta(LocalArtifactServer origin, JarArtifacts artifacts)
    {
        var mavenBase = origin.BaseUrl.TrimEnd('/') + "/maven";
        var meta = new JsonArray
        {
            new JsonObject
            {
                ["loader"] = new JsonObject
                {
                    ["version"] = "0.15.11",
                    ["stable"] = true,
                },
                ["launcherMeta"] = new JsonObject
                {
                    ["min_java_version"] = 21,
                    ["libraries"] = new JsonObject
                    {
                        ["common"] = new JsonArray
                        {
                            FabricLibrary("net.fabricmc:fabric-loader:0.15.11", mavenBase, artifacts.Loader),
                            FabricLibrary("net.fabricmc:intermediary:1.20.1", mavenBase, artifacts.Intermediary),
                            FabricLibrary("net.fabricmc:sponge-mixin:0.12.5", mavenBase, artifacts.Mixin),
                        },
                    },
                },
            },
        };

        return meta.ToJsonString();
    }

    private static JsonObject FabricLibrary(string coordinate, string mavenBase, byte[] bytes) => new()
    {
        ["name"] = coordinate,
        ["url"] = mavenBase,
        ["sha512"] = Convert.ToHexStringLower(SHA512.HashData(bytes)),
        ["size"] = bytes.Length,
    };

    /// <summary>
    /// Compila o main class sintetico com o javac local e empacota 3 jars:
    /// o loader (com o .class), o intermediary e o sponge-mixin.
    /// </summary>
    private static async Task<JarArtifacts> BuildJarsAsync(string root, string javacPath, CancellationToken ct)
    {
        var sourceDir = Path.Combine(root, "java-src", "net", "fabricmc", "devlaunchinjector");
        Directory.CreateDirectory(sourceDir);
        var sourcePath = Path.Combine(sourceDir, "Main.java");
        await File.WriteAllTextAsync(sourcePath, JavaSource, ct);

        var classesDir = Path.Combine(root, "java-classes");
        Directory.CreateDirectory(classesDir);
        await RunToolAsync(javacPath, ["-d", classesDir, sourcePath], root, ct);

        var artifactsDir = Path.Combine(root, "artifacts");
        Directory.CreateDirectory(artifactsDir);

        var loaderJar = Path.Combine(artifactsDir, "fabric-loader-0.15.11.jar");
        ZipFile.CreateFromDirectory(classesDir, loaderJar, CompressionLevel.Optimal, includeBaseDirectory: false);

        var intermediaryJar = Path.Combine(artifactsDir, "intermediary-1.20.1.jar");
        CreateJarWithText(intermediaryJar, "META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n");

        var mixinJar = Path.Combine(artifactsDir, "sponge-mixin-0.12.5.jar");
        CreateJarWithText(mixinJar, "mixin.txt", "sponge-mixin 0.12.5\n");

        return new JarArtifacts(
            await File.ReadAllBytesAsync(loaderJar, ct),
            await File.ReadAllBytesAsync(intermediaryJar, ct),
            await File.ReadAllBytesAsync(mixinJar, ct));
    }

    private static void CreateJarWithText(string jarPath, string entryName, string content)
    {
        using var archive = ZipFile.Open(jarPath, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    private static async Task RunToolAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new XunitException($"Nao foi possivel iniciar {fileName}.");

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new XunitException($"{fileName} nao terminou em 60s.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                throw new XunitException(
                    $"{fileName} falhou com codigo {process.ExitCode}.\nstdout: {stdout}\nstderr: {stderr}");
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // processo ja saiu
                }
            }
        }
    }

    private static string CreateChildPidFile(string instanceDir)
    {
        var directory = Path.Combine(instanceDir, ".rn");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "child-pids.txt");
    }

    private static DownloadManager CreateDownloadManager(string root, HttpClient httpClient)
    {
        var store = new InMemoryDownloadQueue(NullLogger<InMemoryDownloadQueue>.Instance);
        var cache = new FileDownloadCache(
            NullLogger<FileDownloadCache>.Instance,
            Path.Combine(root, "cache"));

        var downloader = new HttpDownloader(
            httpClient,
            Options.Create(new DownloaderOptions
            {
                RetryBaseDelay = TimeSpan.FromMilliseconds(40),
                MaxAttempts = 3,
            }),
            cache,
            NullLogger<HttpDownloader>.Instance);

        return new DownloadManager(
            store,
            downloader,
            Options.Create(new DownloadManagerOptions { MaxConcurrentDownloads = 2 }),
            NullLogger<DownloadManager>.Instance);
    }

    private static async Task<List<string>> ReadUntilAsync(
        ChannelReader<string> reader,
        Func<List<string>, bool> done,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var lines = new List<string>();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            while (await reader.WaitToReadAsync(timeoutCts.Token))
            {
                while (reader.TryRead(out var line))
                {
                    lines.Add(line);
                    if (done(lines))
                    {
                        return lines;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new XunitException(
                $"Timeout de {timeout.TotalSeconds:0}s esperando stdout do jogo. " +
                $"Linhas recebidas: {string.Join(" | ", lines)}");
        }

        if (!done(lines))
        {
            throw new XunitException(
                $"O processo encerrou antes das linhas esperadas. Linhas: {string.Join(" | ", lines)}");
        }

        return lines;
    }

    private static async Task<List<int>> WaitForPidsAsync(string path, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (File.Exists(path))
                {
                    var pids = (await File.ReadAllLinesAsync(path, ct))
                        .Select(static line => int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) ? pid : 0)
                        .Where(static pid => pid > 0)
                        .Distinct()
                        .ToList();

                    if (pids.Count >= 2)
                    {
                        return pids;
                    }
                }
            }
            catch (IOException)
            {
                // o shell ainda esta escrevendo o arquivo
            }

            await Task.Delay(50, ct);
        }

        throw new XunitException($"Timeout de {timeout.TotalSeconds:0}s esperando 2 PIDs em {path}.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (condition())
            {
                return;
            }

            await Task.Delay(50, ct);
        }

        throw new XunitException($"Timeout de {timeout.TotalSeconds:0}s esperando a condicao.");
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void KillPid(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // cleanup best-effort
        }
    }

    private sealed record JarArtifacts(byte[] Loader, byte[] Intermediary, byte[] Mixin);

    private sealed class JvmE2EEnvironment : IDisposable
    {
        public required string Root { get; init; }
        public required string InstanceDir { get; init; }
        public required string JavaPath { get; init; }
        public required int JavaMajor { get; init; }
        public required LocalArtifactServer Origin { get; init; }
        public required HttpClient HttpClient { get; init; }
        public required DownloadManager Manager { get; init; }
        public required ModLoaderRelease Release { get; init; }
        public required string ChildPidFile { get; init; }
        public required string LoaderJarPath { get; init; }
        public required string IntermediaryJarPath { get; init; }
        public required string MixinJarPath { get; init; }

        public void Dispose()
        {
            Manager.Dispose();
            HttpClient.Dispose();
            Origin.Dispose();

            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // diretorio temporario; o runner limpa depois
            }
        }
    }

    /// <summary>
    /// Adaptador de teste que inicia o processo real com stdout/stderr
    /// redirecionados. O <see cref="SystemProcessExecutor"/> de producao herda os
    /// handles e <see cref="Rdvex.Application.Instances.IProcessHandle"/> nao
    /// expoe stdout; sem este adaptador nao seria possivel esperar
    /// "Setting user:"/"LWJGL" de forma deterministica.
    /// </summary>
    private sealed class RedirectingProcessExecutor : IProcessExecutor, IDisposable
    {
        private RedirectingProcessHandle? _handle;

        public IReadOnlyList<string> LastArguments { get; private set; } = [];

        public Dictionary<string, string> LastEnvironment { get; private set; } =
            new(StringComparer.Ordinal);

        public string? LastWorkingDirectory { get; private set; }

        public RedirectingProcessHandle? LastHandle => _handle;

        public Task<IProcessHandle> StartAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            IReadOnlyDictionary<string, string> environmentVariables,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            foreach (var (key, value) in environmentVariables)
            {
                startInfo.Environment[key] = value;
            }

            var process = Process.Start(startInfo)
                ?? throw new XunitException($"Nao foi possivel iniciar {executablePath}.");

            _handle = new RedirectingProcessHandle(process);
            LastArguments = arguments.ToArray();
            LastEnvironment = new Dictionary<string, string>(environmentVariables, StringComparer.Ordinal);
            LastWorkingDirectory = workingDirectory;
            return Task.FromResult<IProcessHandle>(_handle);
        }

        public void Dispose() => _handle?.Dispose();
    }

    private sealed class RedirectingProcessHandle : IProcessHandle
    {
        private readonly Process _process;
        private readonly Channel<string> _stdout = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _stderr = Channel.CreateUnbounded<string>();
        private readonly Task _stdoutPump;
        private readonly Task _stderrPump;
        private bool _disposed;

        public RedirectingProcessHandle(Process process)
        {
            _process = process;
            _stdoutPump = PumpAsync(process.StandardOutput, _stdout.Writer);
            _stderrPump = PumpAsync(process.StandardError, _stderr.Writer);
        }

        public ChannelReader<string> StandardOutput => _stdout.Reader;

        public ChannelReader<string> StandardError => _stderr.Reader;

        public long ProcessId => _process.Id;

        public bool HasExited => _process.HasExited;

        public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

        public bool KilledEntireTree { get; private set; }

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            await _process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(_stdoutPump, _stderrPump);
            return _process.ExitCode;
        }

        public async Task KillAsync(CancellationToken cancellationToken = default)
        {
            if (!_process.HasExited)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                    KilledEntireTree = true;
                }
                catch (InvalidOperationException)
                {
                    // saiu entre a checagem e o kill
                }
            }

            await _process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(_stdoutPump, _stderrPump);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (!_process.HasExited)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // cleanup best-effort
                }
            }

            _process.Dispose();
        }

        private static async Task PumpAsync(StreamReader reader, ChannelWriter<string> writer)
        {
            try
            {
                string? line;
                while ((line = await reader.ReadLineAsync()) is not null)
                {
                    await writer.WriteAsync(line);
                }
            }
            finally
            {
                writer.TryComplete();
            }
        }
    }

    private sealed class RealJavaResolver : IJavaRuntimeResolver
    {
        private readonly JavaRuntimeInfo _info;

        public RealJavaResolver(string javaPath, int major)
        {
            _info = new JavaRuntimeInfo
            {
                Id = "e2e-java",
                ExecutablePath = javaPath,
                MajorVersion = major,
                VersionString = $"Java {major}",
            };
        }

        public Task<IReadOnlyList<JavaRuntimeInfo>> DetectRuntimesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JavaRuntimeInfo>>([_info]);

        public Task<JavaRuntimeInfo?> ResolveAsync(int? minimumMajor, int? maximumMajor, CancellationToken cancellationToken = default) =>
            Task.FromResult<JavaRuntimeInfo?>(_info);

        public Task<JavaRuntimeInfo?> ProvisionAsync(int major, CancellationToken cancellationToken = default) =>
            Task.FromResult<JavaRuntimeInfo?>(_info);
    }

    /// <summary>
    /// Main class sintetico no pacote do Fabric. Imprime as linhas que um
    /// cliente Minecraft imprime cedo, ecoa os argumentos, cria um shell+sleep
    /// filho (para o teste de kill de arvore) e dorme ate ser morto.
    /// </summary>
    private const string JavaSource = """
        package net.fabricmc.devlaunchinjector;

        public final class Main {
            public static void main(String[] args) throws Exception {
                System.out.println("Setting user: RdvexE2E");
                System.out.println("LWJGL Version: 3.3.2+rdvex-e2e");
                System.out.println("java.version: " + System.getProperty("java.version"));
                String env = System.getenv("RDVEX_E2E");
                System.out.println("RDVEX_E2E: " + (env == null ? "<null>" : env));
                for (String arg : args) {
                    System.out.println("arg: " + arg);
                }
                System.out.flush();

                String childPidFile = System.getProperty("rdvex.childPidFile");
                if (childPidFile != null && !childPidFile.isBlank()) {
                    String command = "echo $$ > '" + childPidFile + "'; sleep 30 & echo $! >> '" + childPidFile + "'; wait";
                    Process child = new ProcessBuilder("/bin/sh", "-c", command)
                        .redirectErrorStream(true)
                        .start();
                    System.out.println("child-shell-pid: " + child.pid());
                    System.out.flush();
                }

                Thread.sleep(30_000L);
            }
        }
        """;
}

/// <summary>
/// Marca um teste que exige JDK 21+ (java e javac no PATH). Se o ambiente nao
/// tiver o JDK compativel, o teste e reportado como skip em vez de falhar ou
/// pendurar. Java 25 e aceito: o main class sintetico e compilado localmente.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RequiresJavaFactAttribute : FactAttribute
{
    public RequiresJavaFactAttribute(
        int minimumMajor = 21,
        [CallerFilePath] string sourceFilePath = "",
        [CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
    {
        var javaPath = JavaProbe.FindOnPath("java");
        var javacPath = JavaProbe.FindOnPath("javac");

        if (javaPath is null)
        {
            Skip = "java nao encontrado no PATH.";
            return;
        }

        if (javacPath is null)
        {
            Skip = "javac nao encontrado no PATH; o E2E com JVM real exige um JDK.";
            return;
        }

        var major = JavaProbe.GetMajor(javaPath);
        if (major <= 0)
        {
            Skip = $"Nao foi possivel determinar a versao de {javaPath}.";
            return;
        }

        if (major < minimumMajor)
        {
            Skip = $"Java {minimumMajor}+ e necessario; encontrado Java {major} em {javaPath}.";
        }
    }
}

internal static class JavaProbe
{
    public static string? FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var directory in path.Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(directory, executable);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static int GetMajor(string javaPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = javaPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-version");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return 0;
            }

            if (!process.WaitForExit(5000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // probe best-effort
                }

                return 0;
            }

            var text = process.StandardError.ReadToEnd() + "\n" + process.StandardOutput.ReadToEnd();
            var match = Regex.Match(text, "version \"(\\d+)(?:\\.(\\d+))?");
            if (!match.Success)
            {
                return 0;
            }

            var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (major == 1 && match.Groups[2].Success)
            {
                major = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            }

            return major;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public static int GetJavacMajor(string javacPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = javacPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-version");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return 0;
            }

            if (!process.WaitForExit(5000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // probe best-effort
                }

                return 0;
            }

            // javac imprime "javac 25.0.5" no stdout; JDKs antigos usam "javac 1.8.0_392".
            var text = process.StandardOutput.ReadToEnd() + "\n" + process.StandardError.ReadToEnd();
            var match = Regex.Match(text, "javac\\s+(\\d+)(?:\\.(\\d+))?");
            if (!match.Success)
            {
                match = Regex.Match(text, "version \"(\\d+)(?:\\.(\\d+))?");
            }

            if (!match.Success)
            {
                return 0;
            }

            var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (major == 1 && match.Groups[2].Success)
            {
                major = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            }

            return major;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
