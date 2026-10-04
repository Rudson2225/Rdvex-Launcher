using Microsoft.Extensions.Logging;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Instances;
using RedeNerd.Application.Modpacks;
using RedeNerd.Domain.Instances;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// Orchestrates launching a Minecraft instance. Validates the instance,
/// resolves Java, assembles the classpath, and starts the game process.
/// </summary>
/// <remarks>
/// This service delegates process execution to <see cref="IProcessExecutor"/>
/// and Java detection to <see cref="IJavaRuntimeResolver"/>. It does not implement
/// either concern itself.
/// </remarks>
public sealed class LaunchService : ILaunchService
{
    private readonly IProcessExecutor _processExecutor;
    private readonly IJavaRuntimeResolver _javaResolver;
    private readonly IFileSystem _fileSystem;
    private readonly IModLoaderCatalogue? _loaderCatalogue;
    private readonly ILogger<LaunchService> _logger;

    private readonly Dictionary<string, IProcessHandle> _runningProcesses = new();

    public LaunchService(
        IProcessExecutor processExecutor,
        IJavaRuntimeResolver javaResolver,
        IFileSystem fileSystem,
        ILogger<LaunchService> logger,
        IModLoaderCatalogue? loaderCatalogue = null)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        ArgumentNullException.ThrowIfNull(javaResolver);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);

        _processExecutor = processExecutor;
        _javaResolver = javaResolver;
        _fileSystem = fileSystem;
        _loaderCatalogue = loaderCatalogue;
        _logger = logger;
    }

    public async Task<InstanceLaunchResult> LaunchAsync(
        InstanceLaunchContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Validate();

        // Check if already running
        if (_runningProcesses.ContainsKey(context.InstanceId))
        {
            return InstanceLaunchResult.Fail(
                LaunchErrorCode.AlreadyRunning,
                $"Instance '{context.InstanceId}' is already running.");
        }

        // Validate instance exists
        var instanceDir = context.InstanceDirectory;
        if (!_fileSystem.DirectoryExists(instanceDir))
        {
            return InstanceLaunchResult.Fail(
                LaunchErrorCode.InstanceNotFound,
                $"Instance directory not found: {instanceDir}");
        }

        // Validate Java executable
        if (!_fileSystem.FileExists(context.JavaExecutablePath))
        {
            return InstanceLaunchResult.Fail(
                LaunchErrorCode.JavaNotFound,
                $"Java executable not found: {context.JavaExecutablePath}");
        }

        // Build classpath
        var classpath = BuildClasspath(instanceDir);
        if (classpath.Count == 0)
        {
            return InstanceLaunchResult.Fail(
                LaunchErrorCode.FilesMissing,
                "No classpath entries found. Instance may not be installed.");
        }

        // Main class
        var mainClass = ResolveMainClass(instanceDir);
        _logger.LogInformation(
            "Launching instance {InstanceId} with main class {MainClass} ({ClasspathEntries} classpath entries)",
            context.InstanceId,
            mainClass,
            classpath.Count);

        // Build arguments
        var arguments = BuildArguments(context, classpath, mainClass);

        try
        {
            var process = await _processExecutor.StartAsync(
                context.JavaExecutablePath,
                arguments,
                context.WorkingDirectory ?? instanceDir,
                context.EnvironmentVariables,
                cancellationToken);

            _runningProcesses[context.InstanceId] = process;

            _logger.LogInformation(
                "Launched instance {InstanceId} (PID {ProcessId})",
                context.InstanceId,
                process.ProcessId);

            return InstanceLaunchResult.Ok(process.ProcessId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to launch instance {InstanceId}", context.InstanceId);
            return InstanceLaunchResult.Fail(
                LaunchErrorCode.ProcessStartFailed,
                $"Failed to start process: {ex.Message}");
        }
    }

    public Task<bool> StopAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        if (!_runningProcesses.TryGetValue(instanceId, out var process))
        {
            return Task.FromResult(false);
        }

        try
        {
            process.KillAsync(cancellationToken).GetAwaiter().GetResult();
            _runningProcesses.Remove(instanceId);
            _logger.LogInformation("Stopped instance {InstanceId}", instanceId);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop instance {InstanceId}", instanceId);
            return Task.FromResult(false);
        }
    }

    public Task<InstanceStatus> GetStatusAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        if (_runningProcesses.TryGetValue(instanceId, out var process))
        {
            if (process.HasExited)
            {
                _runningProcesses.Remove(instanceId);
                return Task.FromResult(InstanceStatus.Stopped);
            }

            return Task.FromResult(InstanceStatus.Running);
        }

        return Task.FromResult(InstanceStatus.Ready);
    }

    private List<string> BuildClasspath(string instanceDir)
    {
        var classpath = new List<string>();

        // Add libraries
        var libsDir = Path.Combine(instanceDir, "libraries");
        if (_fileSystem.DirectoryExists(libsDir))
        {
            classpath.AddRange(_fileSystem.EnumerateFiles(libsDir, "*.jar", recursive: true));
        }

        // Add version jar
        var versionsDir = Path.Combine(instanceDir, "versions");
        if (_fileSystem.DirectoryExists(versionsDir))
        {
            classpath.AddRange(_fileSystem.EnumerateFiles(versionsDir, "*.jar", recursive: true));
        }

        return classpath;
    }

    /// <summary>
    /// Resolves the game's entry point from the loader profile FASE 7 records at
    /// install time (<c>.minecraft/loader.json</c>). Vanilla instances have no
    /// profile and fall back to the stock client main class.
    /// </summary>
    private string ResolveMainClass(string instanceDir)
    {
        var loaderProfilePath = Path.Combine(instanceDir, ".minecraft", "loader.json");
        if (_fileSystem.FileExists(loaderProfilePath))
        {
            try
            {
                var json = _fileSystem.OpenRead(loaderProfilePath);
                using var document = System.Text.Json.JsonDocument.Parse(json);
                if (document.RootElement.TryGetProperty("mainClass", out var mainClass) &&
                    mainClass.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var value = mainClass.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value.Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                // An unreadable profile is stale config, not a launch verdict.
                // Fall back to vanilla rather than refusing to start.
                _logger.LogWarning(ex, "Loader profile em {ProfilePath} está ilegível; usando a classe principal vanilla", loaderProfilePath);
            }
        }

        return "net.minecraft.client.main.Main";
    }

    private static List<string> BuildArguments(InstanceLaunchContext context, List<string> classpath, string mainClass)
    {
        var args = new List<string>();
        args.Add($"-Xms{context.MinimumMemoryMB}M");
        args.Add($"-Xmx{context.MaximumMemoryMB}M");
        args.AddRange(context.ExtraJvmArguments);
        args.Add("-cp");
        args.Add(string.Join(Path.PathSeparator, classpath));
        args.Add(mainClass);
        args.AddRange(context.ExtraGameArguments);

        return args;
    }
}