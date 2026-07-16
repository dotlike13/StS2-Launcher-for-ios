namespace Sts2Apple.GodotIosGame.Steam;

internal sealed record SaveSyncResult(int FileCount, int BackupCount, string? BackupDirectory);

internal sealed class SteamSaveSynchronizer
{
    private readonly SteamCloudClient _cloud;
    private readonly string _saveRoot;
    private readonly string _backupRoot;

    public Action<string>? Progress { get; set; }

    public SteamSaveSynchronizer(SteamCloudClient cloud, string saveRoot, string backupRoot)
    {
        _cloud = cloud;
        _saveRoot = Path.GetFullPath(saveRoot);
        _backupRoot = Path.GetFullPath(backupRoot);
    }

    public async Task<SaveSyncResult> DownloadToIphoneAsync(
        CancellationToken cancellationToken = default
    )
    {
        var cloudFiles = (await _cloud.EnumerateFilesAsync(cancellationToken).ConfigureAwait(false))
            .Where(file => IsSavePath(file.Path))
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .ToArray();
        if (cloudFiles.Length == 0)
            throw new InvalidOperationException("Steam Cloud에서 Slay the Spire 2 저장 파일을 찾지 못했습니다.");

        var backupDirectory = CreateBackupDirectory("before-cloud-download");
        var backupCount = 0;
        var writtenCount = 0;

        foreach (var cloudFile in cloudFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Progress?.Invoke($"Steam에서 받는 중 ({writtenCount + 1}/{cloudFiles.Length}): {cloudFile.Path}");
            var target = ResolveSafePath(_saveRoot, cloudFile.Path);
            if (File.Exists(target))
            {
                var backup = ResolveSafePath(backupDirectory, cloudFile.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(target, backup, overwrite: false);
                backupCount++;
            }

            var bytes = await _cloud.DownloadAsync(cloudFile, cancellationToken)
                .ConfigureAwait(false);
            await AtomicWriteAsync(target, bytes, cancellationToken).ConfigureAwait(false);
            File.SetLastWriteTimeUtc(target, cloudFile.Timestamp.UtcDateTime);
            writtenCount++;
        }

        return new SaveSyncResult(
            writtenCount,
            backupCount,
            backupCount == 0 ? null : backupDirectory
        );
    }

    public async Task<SaveSyncResult> UploadFromIphoneAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (!Directory.Exists(_saveRoot))
            throw new DirectoryNotFoundException($"iPhone 저장 폴더가 없습니다: {_saveRoot}");

        var localFiles = Directory.EnumerateFiles(_saveRoot, "*", SearchOption.AllDirectories)
            .Select(path => new
            {
                FullPath = path,
                CloudPath = Path.GetRelativePath(_saveRoot, path).Replace('\\', '/'),
            })
            .Where(file => IsSavePath(file.CloudPath))
            .OrderBy(file => file.CloudPath, StringComparer.Ordinal)
            .ToArray();
        if (localFiles.Length == 0)
            throw new InvalidOperationException("iPhone에서 업로드할 저장 파일을 찾지 못했습니다.");

        var cloudFiles = (await _cloud.EnumerateFilesAsync(cancellationToken).ConfigureAwait(false))
            .Where(file => IsSavePath(file.Path))
            .ToDictionary(file => file.Path, StringComparer.Ordinal);
        var backupDirectory = CreateBackupDirectory("cloud-before-upload");
        var backupCount = 0;

        // Preserve every remote file that this operation is about to replace.
        // If backup fails, uploading does not begin.
        foreach (var local in localFiles)
        {
            if (!cloudFiles.TryGetValue(local.CloudPath, out var remote))
                continue;
            Progress?.Invoke($"기존 Steam 저장 백업 중: {remote.Path}");
            var remoteBytes = await _cloud.DownloadAsync(remote, cancellationToken)
                .ConfigureAwait(false);
            var backup = ResolveSafePath(backupDirectory, remote.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            await File.WriteAllBytesAsync(backup, remoteBytes, cancellationToken)
                .ConfigureAwait(false);
            File.SetLastWriteTimeUtc(backup, remote.Timestamp.UtcDateTime);
            backupCount++;
        }

        var uploadedCount = 0;
        foreach (var local in localFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Progress?.Invoke($"Steam에 올리는 중 ({uploadedCount + 1}/{localFiles.Length}): {local.CloudPath}");
            var bytes = await File.ReadAllBytesAsync(local.FullPath, cancellationToken)
                .ConfigureAwait(false);
            await _cloud.UploadAsync(
                local.CloudPath,
                bytes,
                File.GetLastWriteTimeUtc(local.FullPath),
                cancellationToken
            ).ConfigureAwait(false);
            uploadedCount++;
        }

        return new SaveSyncResult(
            uploadedCount,
            backupCount,
            backupCount == 0 ? null : backupDirectory
        );
    }

    internal static bool IsSavePath(string path)
    {
        path = path.Replace('\\', '/').TrimStart('/');
        if (path.Length == 0 || path.Contains("//", StringComparison.Ordinal))
            return false;
        var segments = path.Split('/');
        if (segments.Any(segment => segment is "." or ".." || segment.Contains(':')))
            return false;

        if (segments.Length == 1)
            return path is "settings.save" or "profile.save";
        if (!segments[0].StartsWith("profile", StringComparison.Ordinal)
            || segments[0].Length == "profile".Length
            || !segments[0]["profile".Length..].All(char.IsAsciiDigit))
        {
            return false;
        }

        return path.EndsWith(".save", StringComparison.Ordinal)
            || path.EndsWith(".run", StringComparison.Ordinal);
    }

    private string CreateBackupDirectory(string operation)
    {
        var directory = Path.Combine(
            _backupRoot,
            $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{operation}"
        );
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string ResolveSafePath(string root, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var resolved = Path.GetFullPath(Path.Combine(root, normalized));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        if (!resolved.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            throw new InvalidDataException($"허용되지 않은 저장 경로입니다: {relativePath}");
        return resolved;
    }

    private static async Task AtomicWriteAsync(
        string target,
        byte[] bytes,
        CancellationToken cancellationToken
    )
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + $".sts2apple-{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); } catch { }
        }
    }
}
