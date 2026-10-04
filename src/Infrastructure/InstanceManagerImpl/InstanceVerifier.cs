using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Installations;
using RedeNerd.Domain.Installations;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

public sealed class InstanceVerifier : IInstanceVerifier
{
    private readonly IFileSystem _fileSystem;
    private readonly IHashService _hashService;
    private readonly ILogger<InstanceVerifier> _logger;
    private readonly string _basePath;

    public InstanceVerifier(
        IFileSystem fileSystem,
        IHashService hashService,
        ILogger<InstanceVerifier> logger)
    {
        _fileSystem = fileSystem;
        _hashService = hashService;
        _logger = logger;
        _basePath = fileSystem.BasePath;
    }

    public async Task<InstanceVerificationReport> VerifyAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        var instancePath = InstanceLayout.InstancePath(_basePath, instanceId);
        var manifestPath = Path.Combine(instancePath, InstanceLayout.ManifestFileName);

        if (!_fileSystem.FileExists(manifestPath))
        {
            return new InstanceVerificationReport
            {
                InstanceId = instanceId,
                IsManifestReadable = false,
                Problems = [$"Manifest not found at {manifestPath}"]
            };
        }

        InstanceManifest manifest;
        try
        {
            var json = await _fileSystem.ReadAllTextAsync(manifestPath, cancellationToken);
            var deserialized = JsonSerializer.Deserialize<InstanceManifest>(json, JsonOptions);
            if (deserialized == null)
            {
                return new InstanceVerificationReport
                {
                    InstanceId = instanceId,
                    IsManifestReadable = false,
                    Problems = ["Failed to deserialize manifest"]
                };
            }
            manifest = deserialized with { InstanceId = instanceId };
        }
        catch (Exception ex)
        {
            return new InstanceVerificationReport
            {
                InstanceId = instanceId,
                IsManifestReadable = false,
                Problems = [$"Failed to read manifest: {ex.Message}"]
            };
        }

        var results = new List<FileVerificationResult>();
        foreach (var expected in manifest.Files)
        {
            var result = await VerifyFileAsync(instancePath, expected, cancellationToken);
            if (result.NeedsRepair)
            {
                _logger.LogDebug("File {Path} needs repair: {Verdict}", expected.Path, result.Verdict);
            }
            results.Add(result);
        }

        var unexpectedFiles = InstanceLayout.FindUnexpectedFiles(
            instancePath,
            _fileSystem,
            manifest.Files.Select(static f => f.Path).ToList());

        var report = new InstanceVerificationReport
        {
            InstanceId = instanceId,
            Files = results,
            UnexpectedFiles = unexpectedFiles,
            IsManifestReadable = true
        };

        if (!report.IsHealthy)
        {
            _logger.LogWarning("Instance {InstanceId} verification found {Count} issues", instanceId, report.RepairableCount);
        }

        return report;
    }

    private async Task<FileVerificationResult> VerifyFileAsync(
        string instancePath,
        ManifestFileEntry expected,
        CancellationToken cancellationToken)
    {
        // Manifest paths are relative to the game directory, not to the instance root.
        var filePath = InstanceLayout.FileFor(instancePath, expected.Path);

        if (!_fileSystem.FileExists(filePath))
        {
            return new FileVerificationResult
            {
                Path = expected.Path,
                Verdict = VerificationVerdict.Missing,
                ExpectedSize = expected.Size,
                Detail = "File not found on disk"
            };
        }

        try
        {
            var actualSize = _fileSystem.GetFileLength(filePath);

            // Size 0 means the provider never declared one: there is nothing to compare, and
            // the digest below still decides the verdict.
            if (expected.Size > 0 && actualSize != expected.Size)
            {
                return new FileVerificationResult
                {
                    Path = expected.Path,
                    Verdict = VerificationVerdict.SizeMismatch,
                    ActualSize = actualSize,
                    ExpectedSize = expected.Size,
                    Detail = $"Size mismatch: expected {expected.Size}, got {actualSize}"
                };
            }

            // The manifest carries whichever digest the provider gave. An entry that only has
            // SHA-1 must not fall back to a size comparison: size alone cannot see a same-size
            // corruption, and that is exactly what repair exists to catch.
            string? declaredDigest;
            string digestAlgorithm;
            if (!string.IsNullOrWhiteSpace(expected.Sha512))
            {
                declaredDigest = expected.Sha512;
                digestAlgorithm = "SHA-512";
            }
            else if (!string.IsNullOrWhiteSpace(expected.Sha1))
            {
                declaredDigest = expected.Sha1;
                digestAlgorithm = "SHA-1";
            }
            else
            {
                declaredDigest = null;
                digestAlgorithm = string.Empty;
            }

            if (declaredDigest is not null)
            {
                using var fs = _fileSystem.OpenRead(filePath);
                var computed = digestAlgorithm == "SHA-512"
                    ? await _hashService.ComputeSha512Async(fs, cancellationToken)
                    : await _hashService.ComputeSha1Async(fs, cancellationToken);

                if (!computed.Equals(declaredDigest, StringComparison.OrdinalIgnoreCase))
                {
                    return new FileVerificationResult
                    {
                        Path = expected.Path,
                        Verdict = VerificationVerdict.Corrupt,
                        ActualSize = actualSize,
                        ExpectedSize = expected.Size,
                        Detail = $"{digestAlgorithm} hash mismatch"
                    };
                }
            }

            return new FileVerificationResult
            {
                Path = expected.Path,
                Verdict = VerificationVerdict.Ok,
                ActualSize = actualSize,
                ExpectedSize = expected.Size
            };
        }
        catch (Exception ex)
        {
            return new FileVerificationResult
            {
                Path = expected.Path,
                Verdict = VerificationVerdict.Unreadable,
                ExpectedSize = expected.Size,
                Detail = $"Failed to verify: {ex.Message}"
            };
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
}