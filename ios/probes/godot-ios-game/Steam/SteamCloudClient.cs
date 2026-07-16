using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using SteamKit2;
using SteamKit2.Internal;

namespace Sts2Apple.GodotIosGame.Steam;

internal sealed record SteamCloudFile(string Path, int Size, DateTimeOffset Timestamp);

// Adapted from Ekyso/StS2-Launcher's SteamKit2 cloud implementation (MIT).
internal sealed class SteamCloudClient : IDisposable
{
    private const uint AppId = 2868840;
    private const int MaxSaveBytes = 64 * 1024 * 1024;
    private readonly SteamConnection _connection;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(45) };

    public Action<string>? Log
    {
        get => _connection.Log;
        set => _connection.Log = value;
    }

    public SteamCloudClient(SteamCredentials credentials)
    {
        _connection = new SteamConnection(credentials.AccountName, credentials.RefreshToken);
    }

    public Task<bool> VerifyOwnershipAsync(CancellationToken cancellationToken = default) =>
        _connection.VerifyOwnershipAsync(cancellationToken);

    public async Task<IReadOnlyList<SteamCloudFile>> EnumerateFilesAsync(
        CancellationToken cancellationToken = default
    )
    {
        var files = new List<SteamCloudFile>();
        uint startIndex = 0;
        const uint pageSize = 500;

        while (true)
        {
            var response = await _connection.SendCloudAsync<
                CCloud_EnumerateUserFiles_Request,
                CCloud_EnumerateUserFiles_Response
            >(
                "EnumerateUserFiles",
                new CCloud_EnumerateUserFiles_Request
                {
                    appid = AppId,
                    start_index = startIndex,
                    count = pageSize,
                },
                cancellationToken
            ).ConfigureAwait(false);

            if (response.files is null || response.files.Count == 0)
                break;

            foreach (var file in response.files)
            {
                if (file.file_size > MaxSaveBytes)
                    throw new InvalidDataException($"Steam Cloud 파일이 너무 큽니다: {file.filename}");
                files.Add(new SteamCloudFile(
                    NormalizePath(file.filename),
                    checked((int)file.file_size),
                    DateTimeOffset.FromUnixTimeSeconds(checked((long)file.timestamp))
                ));
            }

            startIndex += checked((uint)response.files.Count);
            if (response.files.Count < pageSize)
                break;
        }

        WriteLog($"Steam Cloud 파일 {files.Count}개를 확인했습니다.");
        return files;
    }

    public async Task<byte[]> DownloadAsync(
        SteamCloudFile file,
        CancellationToken cancellationToken = default
    )
    {
        if (file.Size == 0)
            return [];

        var response = await _connection.SendCloudAsync<
            CCloud_ClientFileDownload_Request,
            CCloud_ClientFileDownload_Response
        >(
            "ClientFileDownload",
            new CCloud_ClientFileDownload_Request { appid = AppId, filename = file.Path },
            cancellationToken
        ).ConfigureAwait(false);

        if (response.appid != AppId || string.IsNullOrEmpty(response.url_host))
            throw new InvalidOperationException($"Steam Cloud 다운로드 응답이 올바르지 않습니다: {file.Path}");

        var scheme = response.use_https ? "https" : "http";
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{scheme}://{response.url_host}{response.url_path}"
        );
        foreach (var header in response.request_headers)
            request.Headers.TryAddWithoutValidation(header.name, header.value);

        using var httpResponse = await _http.SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        httpResponse.EnsureSuccessStatusCode();
        var data = await httpResponse.Content.ReadAsByteArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (IsZip(data) && response.raw_file_size > 0 && response.raw_file_size != response.file_size)
            data = Decompress(data);
        if (data.Length > MaxSaveBytes)
            throw new InvalidDataException($"압축 해제된 저장 파일이 너무 큽니다: {file.Path}");

        WriteLog($"내려받음: {file.Path} ({data.Length:N0} bytes)");
        return data;
    }

    public async Task UploadAsync(
        string path,
        byte[] bytes,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken = default
    )
    {
        path = NormalizePath(path);
        if (bytes.Length > MaxSaveBytes)
            throw new InvalidDataException($"업로드할 저장 파일이 너무 큽니다: {path}");

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await UploadOnceAsync(path, bytes, timestamp, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (InvalidOperationException exception)
                when (exception.Message.Contains("TooManyPending", StringComparison.Ordinal)
                    && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task UploadOnceAsync(
        string path,
        byte[] rawBytes,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken
    )
    {
        var fileHash = SHA1.HashData(rawBytes);
        var (uploadBytes, compressed) = Compress(rawBytes);
        var beginRequest = new CCloud_ClientBeginFileUpload_Request
        {
            appid = AppId,
            filename = path,
            file_size = checked((uint)uploadBytes.Length),
            raw_file_size = checked((uint)rawBytes.Length),
            file_sha = fileHash,
            time_stamp = checked((ulong)timestamp.ToUnixTimeSeconds()),
            can_encrypt = false,
            is_shared_file = false,
        };

        CCloud_ClientBeginFileUpload_Response beginResponse;
        try
        {
            beginResponse = await _connection.SendCloudAsync<
                CCloud_ClientBeginFileUpload_Request,
                CCloud_ClientBeginFileUpload_Response
            >("ClientBeginFileUpload", beginRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
            when (exception.Message.Contains("DuplicateRequest", StringComparison.Ordinal))
        {
            WriteLog($"변경 없음: {path}");
            return;
        }

        var uploaded = false;
        try
        {
            foreach (var block in beginResponse.block_requests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var scheme = block.use_https ? "https" : "http";
                var method = block.http_method == 2 ? HttpMethod.Post : HttpMethod.Put;
                using var request = new HttpRequestMessage(
                    method,
                    $"{scheme}://{block.url_host}{block.url_path}"
                );

                var body = block.explicit_body_data is { Length: > 0 }
                    ? block.explicit_body_data
                    : uploadBytes.AsSpan(
                        checked((int)block.block_offset),
                        checked((int)block.block_length)
                    ).ToArray();
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(
                    "application/octet-stream"
                );
                foreach (var header in block.request_headers)
                    request.Headers.TryAddWithoutValidation(header.name, header.value);

                using var response = await _http.SendAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
            }
            uploaded = true;
        }
        finally
        {
            var commit = await _connection.SendCloudAsync<
                CCloud_ClientCommitFileUpload_Request,
                CCloud_ClientCommitFileUpload_Response
            >(
                "ClientCommitFileUpload",
                new CCloud_ClientCommitFileUpload_Request
                {
                    transfer_succeeded = uploaded,
                    appid = AppId,
                    file_sha = fileHash,
                    filename = path,
                },
                cancellationToken
            ).ConfigureAwait(false);
            if (uploaded && !commit.file_committed)
                throw new InvalidOperationException($"Steam Cloud commit 실패: {path}");
        }

        if (!uploaded)
            throw new InvalidOperationException($"Steam Cloud 업로드 실패: {path}");
        WriteLog($"업로드함: {path} ({rawBytes.Length:N0} bytes, compressed={compressed})");
    }

    private static string NormalizePath(string path) =>
        path.Replace("user://", string.Empty, StringComparison.Ordinal)
            .Replace('\\', '/')
            .TrimStart('/');

    private static bool IsZip(byte[] data) =>
        data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4b && data[2] == 0x03 && data[3] == 0x04;

    private static (byte[] Data, bool Compressed) Compress(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("data", CompressionLevel.Optimal);
            using var stream = entry.Open();
            stream.Write(raw);
        }
        var zipped = output.ToArray();
        return zipped.Length < raw.Length ? (zipped, true) : (raw, false);
    }

    private static byte[] Decompress(byte[] data)
    {
        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        if (archive.Entries.Count != 1 || archive.Entries[0].Length > MaxSaveBytes)
            throw new InvalidDataException("Steam Cloud ZIP 구조가 올바르지 않습니다.");
        using var input = archive.Entries[0].Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private void WriteLog(string message)
    {
        Console.WriteLine($"[Sts2Apple/Cloud] {message}");
        Log?.Invoke(message);
    }

    public void Dispose()
    {
        _http.Dispose();
        _connection.Dispose();
    }
}
